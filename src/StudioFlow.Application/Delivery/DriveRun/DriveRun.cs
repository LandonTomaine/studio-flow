using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery.QueueStory;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.DriveRun;

public sealed partial class DriveRun(IRuns runs, IProjects projects, AuthorizeStory authorization,
    IDeliveryRepository repository, IConversations conversations, TimeProvider clock)
{
    private DateTimeOffset Now => clock.GetUtcNow();

    public async Task Handle(Guid id, CancellationToken ct)
    {
        var run = runs.Get(id);
        try
        {
            if (!run.CodexDelivery && run.Policy is not null && !run.Held && !run.CheckReviewer &&
                (run.Stage == Stage.Driving || run.Stage == Stage.Preparing && run.ReconciliationPending))
            {
                await RecoverLegacyTurn(run, ct);
                return;
            }
            if (run.ReviewerLocked)
            {
                // A previous process may have exited between the override and
                // its reset. This pass cannot start or continue a model turn.
                if (run.Held && run.Interruption == Interruption.Pending)
                {
                    await RecoverHold(run, ct);
                }
                else if (run.Stage == Stage.Blocked && !run.CheckReviewer)
                {
                    return;
                }

                var stopped = await CheckInterruptedTurn(runs.Get(id), ct);
                await RestoreReviewer(id, recovering: true, ct);
                if (stopped)
                {
                    Block(id, "Codex stopped. Resume to continue in the same conversation.");
                }

                return;
            }
            if (run.Held && run.Interruption != Interruption.Pending)
            {
                return;
            }

            if (!run.Held && !run.InFlight && run.Stage != Stage.Queued)
            {
                return;
            }

            // FinishTurn may have saved the delivery before the process recorded its waiting state.
            if (run is { CodexDelivery: true, Stage: Stage.Driving, Dispatch: null, ActiveTurn: null, Held: false })
            {
                if (run.CompletedDispatch.HasValue && (run.ReconciliationPending || run.CodexReport.HasValue))
                {
                    RecordCodexOutcome(projects.Get(run.Project), id);
                }
                else
                {
                    Block(id, "Check the previous Codex turn and resume the ticket when ready.");
                }
                return;
            }

            bool scoped = ConsumeSelection(run);
            Workspace? project;
            try
            {
                project = await Execute(run, scoped, ct);
            }
            finally
            {
                // Execute disposes its stdio client before any new connection.
                // A cancelled process leaves the durable lock for recovery.
                if (!ct.IsCancellationRequested && runs.Get(id).Review is { Restored: false })
                {
                    await CheckInterruptedTurn(runs.Get(id), ct);
                    await RestoreReviewer(id, recovering: false, ct);
                }
            }
            if (project is null)
            {
                return;
            }

            if (run.CodexDelivery)
            {
                RecordCodexOutcome(project, id);
            }
            else
            {
                await ReconcileLegacy(project, id, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (FlowException ex)
        {
            var stopped = runs.Get(id);
            var unavailable = stopped.Thread is null && stopped.BaseRevision is not null && !stopped.ThreadUncertain;
            Block(id, ex.Message, ex.Denied ? Blocker.Access : unavailable ? Blocker.Environment : null);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
            or System.Text.Json.JsonException or KeyNotFoundException or TimeoutException or FormatException)
        {
            Block(id, "Could not reconcile the local tools or Codex connection. Inspect the existing work before resuming.", Blocker.Environment);
        }
    }

    private sealed record TurnPlan(Run Run, Purpose Purpose, Func<Run, Ticket, string> Instructions);

    private async Task<TurnPlan?> PrepareCodexTurn(Workspace project, Run run, CancellationToken ct)
    {
        await authorization.Recheck(project, run, ct);
        if (runs.Get(run.Id).Held)
        {
            return null;
        }

        repository.PrepareCodexWorkspace(run);
        var purpose = run.Thread is null && run.ContinuesRun is null ? Purpose.Implement :
            run.Stage == Stage.Queued && run.Purpose == Purpose.Feedback ? Purpose.Feedback : Purpose.Recover;
        return new(run, purpose, (current, ticket) => CodexAssignment.Create(project, current, ticket));
    }

    private async Task<Workspace?> Execute(Run run, bool scoped, CancellationToken ct)
    {
        var id = run.Id;
        if (run.Held)
        {
            await RecoverHold(run, ct);
            return null;
        }
        if (run.PermissionStopped)
        {
            throw new FlowException("A prior operation stopped at a permission check. Check the original turn and authorization before resuming.");
        }

        if (run.AwaitingPermission)
        {
            throw new FlowException("Runner restarted during an interactive decision. No permission can be replayed. Check the original turn before resuming.");
        }

        var project = projects.Get(run.Project);
        if (run.Thread is null && (run.Stage == Stage.Opening || run.ThreadUncertain))
        {
            throw new FlowException("Codex connection was interrupted before its ID was confirmed. Check the conversation manually.");
        }

        if (run.Intent is not null)
        {
            throw new FlowException("Reconcile the pending story update before another dispatch.");
        }

        var plan = run.CodexDelivery ? await PrepareCodexTurn(project, run, ct) : await PrepareLegacyTurn(project, run, ct);
        if (plan is null)
        {
            return null;
        }

        run = plan.Run;
        var purpose = plan.Purpose;
        if (scoped)
        {
            await BeginAttempt(run, ct);
            run = runs.Get(id);
            if (run.Held)
            {
                return null;
            }
        }
        bool opening = run.Thread is null;
        // Mark the uncertain boundary immediately before thread/start. A missing CLI
        // or failed initialize is retryable because no conversation was requested.
        bool BeginThread()
        {
            var decision = runs.Update(id, r => r.Held || r.Thread.HasValue || r.ThreadUncertain ? r :
                (r with { Stage = Stage.Opening, ThreadUncertain = true })
                    .Note(Now, "Codex", "Opening the original local conversation."));
            return !decision.Held && decision.Stage == Stage.Opening && !decision.Thread.HasValue;
        }

        await using var session = conversations.Create(scoped ? Reviewer.AutoReview : null);
        var info = await session.Connect(run, ct, opening ? BeginThread : null, execution: true);
        if (info.Id == Guid.Empty || (run.Thread is Guid expected && info.Id != expected))
        {
            throw new FlowException("Codex did not return the original conversation. Work is held.");
        }

        bool confirmed = info.ReviewerConfirmed && info.Reviewer != Reviewer.Unknown &&
            (scoped ? info.Reviewer == Reviewer.AutoReview : opening || info.Reviewer == run.ExpectedReviewer);
        run = runs.Update(id, r => (r with
        {
            Stage = r is { CodexDelivery: true, Stage: Stage.Opening, Held: true } ? Stage.Blocked : r.Stage,
            Thread = info.Id,
            ThreadUncertain = false,
            NativeControls = info.NativeControls,
            OriginalReviewer = opening && confirmed ? info.Reviewer : r.ExpectedReviewer,
            ReviewerMismatch = !confirmed
        }).Note(Now, "Codex", opening ? "Original thread saved." : "Reconnected to the original thread."));
        if (run.Held)
        {
            if (run.Interruption == Interruption.Pending)
            {
                await ConfirmHold(run, info, session, ct);
            }

            return null;
        }
        if (!confirmed)
        {
            throw new FlowException("Codex did not confirm the requested reviewer. No turn started. Check the native approval settings.");
        }

        if (scoped || run.Policy is not null && !opening && run.Dispatch is null)
        {
            VerifyIdle(run, info);
        }

        if (info.Busy)
        {
            throw new FlowException("A Codex turn is still active. Check the original thread before resuming.");
        }

        if (run.Dispatch.HasValue && run.Stage == Stage.Driving)
        {
            if (run.CodexDelivery && (info.LastTurn is null || info.Status is null))
            {
                throw new FlowException("The previous Codex turn is unconfirmed. Check the original thread before resuming.");
            }

            if (!info.Ours && (info.LastTurn is not null || run.ActiveTurn is not null))
            {
                throw new FlowException("The last turn cannot be attributed to this run. Inspect the original conversation.");
            }

            if (info.Ours && info.Status == "completed")
            {
                FinishTurn(id, info.LastTurn, true);
                return project;
            }
            if (info.Status is not ("interrupted" or "failed" or "cancelled" or null))
            {
                throw new FlowException("The previous turn is not confirmed idle. Check Codex.");
            }

            if (info.Ours && info.Status is "interrupted" or "failed" or "cancelled")
            {
                // The prior turn is known to have stopped. A refused retry must show
                // the current blocker, without leaving an uncertain turn in the slot.
                FinishTurn(id, info.LastTurn);
                run = runs.Get(id);
                if (run.Held)
                {
                    return null;
                }
            }
        }
        info.RequireVerifiedSandbox();
        ModelChoice.Confirm(run, info);
        if (!scoped && run.Settings?.Reviewer is not null)
        {
            info = await ApplyTicketReviewer(run, info, session, ct);
            info.RequireVerifiedSandbox();
            run = runs.Get(id);
            if (run.Held)
            {
                return null;
            }
        }
        var ticket = await authorization.Recheck(project, run, ct);
        if (purpose == Purpose.Publish && !await CanPublish(project, run, ct))
        {
            return null;
        }

        var dispatch = run.Review is { Restored: false } attempt ? attempt.Dispatch : Guid.NewGuid();
        // Record the warning and dispatch together. A stop after this write is handled by Drive.
        run = runs.Update(id, r =>
        {
            if (r.Held)
            {
                return r;
            }
            if (info.Sandbox == FileSandbox.FullAccess)
            {
                r = r.Note(Now, "Permission warning",
                    "Codex is using Full access. It can read or change files outside this checkout.");
            }

            return (r with
            {
                Stage = Stage.Driving,
                Dispatch = dispatch,
                NativeControls = info.NativeControls,
                ConfirmedSettings = r.ConfirmedSettings ?? (r.Settings is null ? null : new(info.Model, info.Effort, info.Reviewer)),
                Tested = purpose == Purpose.Verify ? null : r.Tested,
                ReviewedWithFreshTest = purpose == Purpose.Publish && r.ReviewedWithFreshTest,
                Publication = purpose == Purpose.Publish ? r.Publication! with { Dispatch = dispatch, Claimed = r.Publisher is null ? null : false } : r.Publication,
                ActiveTurn = null,
                Purpose = purpose,
                Checks = null,
                CodexReport = null,
                Blocker = null,
                Message = null
            }).Note(Now, "Dispatch", $"Verified {ticket.Column} at story revision {ticket.Rev}.");
        });

        if (run.Held)
        {
            return null;
        }

        var commandStarts = new Dictionary<string, (string Command, string? Revision)>();
        var instructions = plan.Instructions(run, ticket);
        var result = await session.Drive(run, instructions,
            e => Observe(id, e, commandStarts, ct), () => runs.Get(id).Held, ct);
        run = runs.Get(id);
        if (run.Held)
        {
            MarkHold(id, result.Status is "interrupted" or "completed" or "cancelled" or "failed");
            return null;
        }
        if (result.Status != "completed" || result.Error is not null)
        {
            if (result.Status is "failed" or "interrupted" or "cancelled" or "completed")
            {
                FinishTurn(id, run.ActiveTurn);
            }

            throw new FlowException(result.Error ?? $"Codex turn {result.Status}. Check the original thread.");
        }
        FinishTurn(id, run.ActiveTurn, true);
        return project;
    }

    private void RecordCodexOutcome(Workspace project, Guid id) =>
        runs.Update(id, current => current.Held ? current : (current with
        {
            Stage = Stage.Blocked,
            Reported = repository.RequiredPrUrls(project, current),
            PollError = null,
            NextPoll = null,
            ReconciliationPending = false,
            Message = current.CodexReport switch
            {
                DeliveryReport.Ready => null,
                DeliveryReport.Waiting or DeliveryReport.WaitingReview or DeliveryReport.WaitingChecks or DeliveryReport.WaitingBoth or DeliveryReport.WaitingPublish => null,
                DeliveryReport.Blocked => "Codex reported a blocker. Open the conversation for details.",
                _ => "Codex did not report a delivery outcome. Inspect the original conversation or resume to recover."
            }
        }).Note(Now, "Codex", "Delivery outcome recorded without a Studio Flow Git or board write."));

    private void FinishTurn(Guid id, string? turn, bool completed = false) => runs.Update(id, r =>
        r with
        {
            ActiveTurn = null,
            LastTurn = turn,
            CompletedDispatch = completed && r.CodexDelivery ? r.Dispatch : r.CompletedDispatch,
            Dispatch = null,
            ReconciliationPending = completed && r.Policy is not null && (r.CodexDelivery || r.Review is { Restored: false }),
            ReviewedWithFreshTest = completed && turn is not null && r.Pending.Length > 0 &&
                (r.Purpose == Purpose.Publish ? r.ReviewedWithFreshTest : r.LocalPassed && r.Tested?.Turn == turn)
        });

    private void Block(Guid id, string reason, Blocker? blocker = null) => runs.Update(id, r =>
        Blocked(r, reason) with
        {
            BoardMessage = null,
            Blocker = r.Policy is null || r.Held || r.Purpose == Purpose.Verify ? null :
            r.Purpose == Purpose.Publish && (blocker is not null || r.PermissionStopped || r.AwaitingPermission) ? Blocker.Publication :
            r.PermissionStopped || r.AwaitingPermission ? Blocker.Access : blocker
        });

    private Run Blocked(Run r, string reason) =>
        (r with
        {
            Stage = Stage.Blocked,
            CheckReviewer = false,
            AwaitingPermission = false,
            Message = reason,
            ManualHandoff = r.RequiresNewChat || r.CodexDelivery && Run.WriterConflict(reason),
            Interruption = r.Interruption == Interruption.Pending ? Interruption.Failed : r.Interruption
        })
        .Note(Now, "Attention", reason);
}
