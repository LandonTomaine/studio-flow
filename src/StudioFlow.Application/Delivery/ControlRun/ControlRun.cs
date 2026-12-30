using StudioFlow.Application.Delivery.QueueStory;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.ControlRun;

public sealed partial class ControlRun(IRuns runs, INativeCodex native, AuthorizeStory authority, TimeProvider clock)
{
    public void Open(Guid id)
    {
        // Serialize the handoff check with the durable reviewer lock.
        runs.Update(id, run =>
        {
            if (run.CodexDelivery && run.Stage != Stage.Closed && !run.CanContinueInNewChat)
            {
                throw new FlowException(run.RequiresNewChat
                    ? "Wait until the runner has stopped and the original reviewer is verified."
                    : "Follow Updates here, or choose Take over in Codex to switch to manual work.");
            }

            if (run.ReviewerLocked)
            {
                throw new FlowException("Wait for the original reviewer to be verified before opening Codex.");
            }

            if (run.NeedsTurnStop)
            {
                throw new FlowException("Wait until the runner has confirmed the turn stopped before opening Codex.");
            }

            native.Open(run.Thread ?? throw new FlowException("Codex has not returned a thread yet."));
            return run;
        });
    }

    public Run Suspend(Guid id, Hold action)
    {
        if (action == Hold.None)
        {
            throw new FlowException("Choose a manual hold.");
        }

        var saved = runs.Update(id, run =>
        {
            if (action == Hold.TakenOver && run.Thread is null)
            {
                throw new FlowException("The conversation is not available yet.");
            }

            if (run.Stage == Stage.Closed)
            {
                throw new FlowException(run.CodexDelivery ? "This run has ended." : "The PR is closed.");
            }

            var pending = run.ActiveTurn is not null || run.Dispatch.HasValue || run.UnconfirmedTurn;
            return (run with
            {
                // A saved thread without a dispatch has no turn to interrupt.
                Stage = run is { CodexDelivery: true, Stage: Stage.Opening, Thread: not null } && !pending
                    ? Stage.Blocked : run.Stage,
                Hold = action,
                ManualHandoff = run.RequiresNewChat || run.CodexDelivery && action == Hold.TakenOver,
                Interruption = pending ? Interruption.Pending : Interruption.None,
                Message = pending ? "Waiting for confirmation from Codex." : "Studio Flow will not start work until manual resume."
            }).Note(clock.GetUtcNow(), "Control", $"Manual hold saved · {action}.");
        });
        // Opening the native client is deliberately after the atomic hold.
        if (action == Hold.TakenOver && !saved.ReviewerLocked && !saved.NeedsTurnStop &&
            (!saved.CodexDelivery || saved.CanContinueInNewChat))
        {
            Open(id);
        }

        return saved;
    }

    public Run Release(Guid id, bool finishedInCodex = false) => runs.Update(id, run =>
    {
        if (run.RequiresNewChat && !finishedInCodex)
        {
            throw new FlowException("Finish your work in Codex before releasing the queue.");
        }

        if (!run.CanRelease)
        {
            throw new FlowException("Stop the turn and verify its reviewer before releasing this ticket.");
        }

        return (run with
        {
            Stage = Stage.Closed,
            Hold = Hold.Stopped,
            CodexReport = null,
            PollError = null,
            Message = "Cancelled locally. The checkout, PRs and board are unchanged."
        }).Note(clock.GetUtcNow(), "Control", "Developer released the queue without marking delivery complete.");
    });

    public Run ReturnRejectedModelToQueueOptions(Guid id) => runs.Update(id, run =>
    {
        if (!run.CanRetryRejectedModel)
        {
            throw new FlowException("Only a model rejection before any work started can be retried with new settings.");
        }

        return (run with { Stage = Stage.Closed, Message = "Codex rejected the model before work started." })
            .Note(clock.GetUtcNow(), "Queue", "Ended this attempt. A new run can use different settings.");
    });

    public void CheckReviewer(Guid id) => runs.Update(id, run =>
    {
        if (run.Stage != Stage.Blocked || !run.ReviewerLocked || !run.Thread.HasValue ||
            (run.UnconfirmedTurn && (!run.CodexDelivery || run.ActiveTurn is null || run.Held)) ||
            run.Interruption == Interruption.Pending || run.CheckReviewer)
        {
            throw new FlowException("No idle blocked conversation is ready for a reviewer check.");
        }

        return (run with { CheckReviewer = true, Message = "Checking the original reviewer without starting a turn." })
            .Note(clock.GetUtcNow(), "Reviewer", "Reviewer verification requested. Work remains stopped.");
    });

    public void ConfirmStopped(Guid id) => runs.Update(id, run =>
    {
        if (!run.UnconfirmedTurn || !run.Thread.HasValue || run.Interruption == Interruption.Pending)
        {
            throw new FlowException("No uncertain runner turn to reconcile.");
        }

        return (run with
        {
            Hold = run.Held ? run.Hold : Hold.Stopped,
            Interruption = Interruption.Pending,
            Message = "Checking only the previous runner turn. Manual hold is active."
        }).Note(clock.GetUtcNow(), "Control", "Requested a stop check. No new model turn will start.");
    });

    private static Purpose ResumePurpose(Run run)
    {
        if (run.ReconciliationPending || run.Purpose == Purpose.Verify)
        {
            return run.Purpose;
        }

        if (run.Purpose == Purpose.Publish && run.Publication is { } grant && (grant.AccessDenied || run.Pr?.Revision != grant.Revision))
        {
            return Purpose.Publish;
        }

        if (run.CanCheckPrFeedback || run.Pending.Length > 0)
        {
            return Purpose.Feedback;
        }

        return run.Thread.HasValue ? Purpose.Recover : Purpose.Implement;
    }

    public async Task<Run> Resume(Workspace workspace, Guid id, CancellationToken ct)
    {
        var run = runs.Get(id);
        if (run.Project != workspace.Key || (!run.Held && run.Stage != Stage.Blocked) || run.Stage == Stage.Closed)
        {
            throw new FlowException("Only a held or blocked run can be resumed.");
        }

        if (run.RequiresNewChat)
        {
            throw new FlowException("Use Return to runner to start a new chat for this ticket.");
        }

        if (run.CanRetryRejectedModel)
        {
            throw new FlowException("Choose a different model instead of resuming this attempt.");
        }

        if (run.ReviewerLocked)
        {
            throw new FlowException("Verify the original reviewer before resuming.");
        }

        if (run.Intent is not null)
        {
            throw new FlowException("Reconcile the pending story update before resuming.");
        }

        if (run.Interruption == Interruption.Pending || run.ActiveTurn is not null || run.UnconfirmedTurn)
        {
            throw new FlowException("Confirm the prior Codex turn has stopped before resuming.");
        }

        if (run.Thread is null && (run.Stage == Stage.Opening || run.ThreadUncertain))
        {
            throw new FlowException("Thread creation was interrupted. Check Codex before proceeding.");
        }

        await authority.Recheck(workspace, run, ct);
        return runs.Update(id, current =>
        {
            if (current.RequiresNewChat || current.Intent is not null || current.ReviewerLocked || current.Hold != run.Hold || current.Stage != run.Stage || current.ActiveTurn is not null ||
                current.Interruption == Interruption.Pending || current.UnconfirmedTurn || current.Thread != run.Thread)
            {
                throw new FlowException("Run changed while checking permissions. Review its current status.");
            }

            return (current with
            {
                Hold = Hold.None,
                // A restart of a denied turn must stop. Only explicit resume
                // requests a readback, still ahead of the queued tickets.
                Stage = current switch
                {
                    { ReconciliationPending: false } => Stage.Queued,
                    { Purpose: Purpose.Publish, Publication.AccessDenied: true } => Stage.Preparing,
                    _ => Stage.Driving
                },
                PermissionStopped = false,
                Message = null,
                Blocker = null,
                BoardMessage = null,
                PollError = null,
                Checks = null,
                Interruption = Interruption.None,
                Purpose = ResumePurpose(current)
            }).Note(clock.GetUtcNow(), "Control", "Manual resume requested. Eligibility will be checked again at dispatch.");
        });
    }
}
