using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.DriveRun;

public sealed partial class DriveRun
{
    private sealed record Selection(Guid Id, Guid Thread, string LastTurn, int Turns);
    private Selection? selected;
    private bool selectionUsed;

    // Set by the operator terminal after taking the exclusive runner lease.
    // Never accept this choice from a web request, repo or review comment.
    public void SelectAutoReview(Run run)
    {
        if (selectionUsed || run.Stage != Stage.Blocked || !CanSelect(run))
        {
            throw new FlowException("Choose a stopped, unheld initial delivery with a verified human reviewer and original thread. A past opt-in cannot be reused.");
        }

        selectionUsed = true;
        selected = new(run.Id, run.Thread!.Value, run.LastTurn!, run.ModelTurns);
    }

    private static bool CanSelect(Run r) =>
        r.Settings?.Reviewer is null && !r.Held && r.Thread is not null && r.Thread != Guid.Empty && !string.IsNullOrWhiteSpace(r.LastTurn) &&
        r.ModelTurns > 0 && r.ExpectedReviewer == Reviewer.User && r.Review is null && !r.ReviewerLocked &&
        !r.UnconfirmedTurn && !r.AwaitingPermission && r.ActiveTurn is null && r.Dispatch is null &&
        r.Pending.Length == 0 && r.Handled.Length == 0 && r.Purpose != Purpose.Feedback && r.Pr is null && !r.Linked;

    private bool ConsumeSelection(Run run)
    {
        if (selected is not { } choice || choice.Id != run.Id)
        {
            return false;
        }

        selected = null;
        if (run.Stage != Stage.Queued || !CanSelect(run) || run.Thread != choice.Thread ||
            run.LastTurn != choice.LastTurn || run.ModelTurns != choice.Turns)
        {
            throw new FlowException("The selected delivery changed. No reviewer was requested.");
        }

        return true;
    }

    private static void VerifyIdle(Run run, ThreadInfo info)
    {
        if (info.Id != run.Thread || info.Busy || info.LastTurn != run.LastTurn ||
            !(info.Status is "completed" or "failed" or "interrupted" or "cancelled" ||
                info.Status is null && run.LastTurn is null && run.ModelTurns == 0))
        {
            throw new FlowException("Cannot verify the idle original conversation and last turn. Check Codex before continuing.");
        }
    }

    private async Task BeginAttempt(Run run, CancellationToken ct)
    {
        if (!CanSelect(run))
        {
            throw new FlowException("The delivery is no longer eligible for the requested reviewer. Check the existing work.");
        }
        // Verify the previous setting without changing it. The display label
        // in an older run file alone never authorizes an override.
        await using var probe = conversations.Create();
        var info = await probe.Connect(run, ct);
        if (!info.ReviewerConfirmed || info.Reviewer != Reviewer.User)
        {
            runs.Update(run.Id, r => r with { ReviewerMismatch = true });
            throw new FlowException("Codex did not confirm the original human reviewer. No override was sent.");
        }
        VerifyIdle(run, info);
        info.RequireVerifiedSandbox();
        runs.Update(run.Id, r =>
        {
            if (!CanSelect(r) || r.Stage != Stage.Queued || r.Thread != run.Thread || r.LastTurn != run.LastTurn)
            {
                throw new FlowException("Run changed while verifying the original reviewer. No override was sent.");
            }

            return (r with
            {
                Stage = Stage.Driving,
                OriginalReviewer = info.Reviewer,
                Review = new(info.Id, Guid.NewGuid(), info.Reviewer, false)
            }).Note(Now, "Reviewer", "Original reviewer verified. Native handoff and feedback held for one delivery attempt.");
        });
    }

    private async Task<ThreadInfo> ApplyTicketReviewer(Run run, ThreadInfo current, IConversation session, CancellationToken ct)
    {
        if (run.Settings?.Reviewer is not Reviewer wanted || current.Reviewer == wanted)
        {
            return current;
        }

        VerifyIdle(run, current);
        var locked = runs.Update(run.Id, r =>
        {
            if (r.Held || r.ReviewerLocked || r.Thread != current.Id || r.ActiveTurn is not null ||
                r.LastTurn != current.LastTurn || r.Dispatch.HasValue || r.ExpectedReviewer != current.Reviewer)
            {
                throw new FlowException("The original thread changed before selecting a reviewer. Work is held.");
            }

            return (r with
            {
                Stage = Stage.Driving,
                Review = new(current.Id, Guid.NewGuid(), current.Reviewer, false)
            }).Note(Now, "Reviewer", "Original reviewer verified. Handoff held during this runner turn.");
        });
        var applied = await session.SetReviewer(locked, current, ct);
        if (applied.Id != current.Id || !applied.ReviewerConfirmed || applied.Reviewer != wanted ||
            applied.Model != current.Model || applied.Effort != current.Effort || applied.Sandbox != current.Sandbox)
        {
            throw new FlowException("Codex did not confirm this ticket's reviewer, model and unchanged sandbox. No turn started.");
        }

        VerifyIdle(locked, applied);
        return applied;
    }

    private async Task<ThreadInfo> InspectReviewer(Run run, Reviewer? request, CancellationToken ct)
    {
        await using var session = conversations.Create(request);
        var info = await session.Connect(run, ct);
        VerifyIdle(run, info);
        if (info.Reviewer == Reviewer.Unknown)
        {
            throw new FlowException("Codex did not report the current reviewer. No new turn can start.");
        }

        return info;
    }

    private async Task<bool> CheckInterruptedTurn(Run run, CancellationToken ct)
    {
        if (!run.CodexDelivery || run.Held || run.Thread is not Guid thread || run.ActiveTurn is not string turn ||
            run.Dispatch is not Guid dispatch || run.Review is not { Restored: false } scope ||
            scope.Thread != thread || scope.Dispatch != dispatch)
        {
            return false;
        }

        void RequireSameTurn(Run current)
        {
            if (current.Thread != thread || current.ActiveTurn != turn || current.Dispatch != dispatch ||
                current.Review != scope || current.Hold != run.Hold)
            {
                throw new FlowException("The Codex run changed during recovery.");
            }
        }

        // A restart during the probe must resume verification only, even if the display text changes.
        if (!run.CheckReviewer)
        {
            run = runs.Update(run.Id, current =>
            {
                RequireSameTurn(current);
                return current with { Stage = Stage.Blocked, CheckReviewer = true };
            });
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await using var probe = conversations.Create();
            var info = await probe.Connect(run, deadline.Token);
            if (info.Id != thread || info.LastTurn != turn || !info.Ours || info.Busy ||
                info.Status is not ("interrupted" or "cancelled" or "failed" or "completed"))
            {
                throw new FlowException("Could not confirm that the previous Codex turn stopped.");
            }

            runs.Update(run.Id, current =>
            {
                RequireSameTurn(current);
                return (current with { ActiveTurn = null, LastTurn = turn, Dispatch = null })
                    .Note(Now, "Turn status", "Previous Codex turn confirmed stopped without restarting work.");
            });
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FlowException("Could not confirm that the previous Codex turn stopped.");
        }
    }

    private async Task RestoreReviewer(Guid id, bool recovering, CancellationToken ct)
    {
        var run = runs.Get(id);
        if (!run.ReviewerLocked)
        {
            return;
        }

        if (run.Thread is null || run.Dispatch.HasValue || run.ActiveTurn is not null || run.UnconfirmedTurn)
        {
            throw new FlowException("Confirm the previous turn has stopped before checking the reviewer.");
        }

        var prior = run.ExpectedReviewer;
        var pending = run.Review is { Restored: false };
        if (pending && (run.Review!.Thread != run.Thread || prior == Reviewer.Unknown || prior != run.Review.Prior))
        {
            throw new FlowException("The saved reviewer does not match the original conversation. No setting was changed.");
        }

        // Always check identity and idle state with no override first. A
        // disconnect can already have restored the old setting. Never reset
        // an active, changed or unidentified conversation.
        if (pending)
        {
            var before = await InspectReviewer(run, null, ct);
            if (before.Reviewer != prior && before.Reviewer == (run.Settings?.Reviewer ?? Reviewer.AutoReview))
            {
                var restored = await InspectReviewer(run, prior, ct);
                if (!restored.ReviewerConfirmed || restored.Reviewer != prior)
                {
                    throw new FlowException("Codex did not restore the prior reviewer. Verify the original thread before handoff.");
                }
            }
            else if (!before.ReviewerConfirmed || before.Reviewer != prior)
            {
                throw new FlowException("The prior reviewer cannot be verified. No setting was changed.");
            }
        }

        // A separate client must observe the prior reviewer without asking
        // for an override. A successful reset response alone is insufficient.
        var confirmed = await InspectReviewer(run, null, ct);
        if (!confirmed.ReviewerConfirmed || confirmed.Reviewer != prior)
        {
            throw new FlowException("Codex has not verified the original reviewer on a fresh connection. Handoff is held.");
        }

        runs.Update(id, current =>
        {
            if (current.Thread != run.Thread || current.Review != run.Review || current.LastTurn != run.LastTurn ||
                current.Dispatch.HasValue || current.ActiveTurn is not null)
            {
                throw new FlowException("The original conversation changed during reviewer verification. Check it again.");
            }

            var restored = (current with
            {
                OriginalReviewer = prior,
                NativeControls = confirmed.NativeControls,
                Review = current.Review is { } scope ? scope with { Restored = true } : null,
                ReviewerMismatch = false,
                CheckReviewer = false
            }).Note(Now, "Reviewer", "Original reviewer confirmed on a separate connection to the same thread.");
            return recovering ? Blocked(restored, restored.Held
                ? "Original reviewer verified. Manual hold remains active. Open the original thread when ready."
                : "Original reviewer verified. Check the existing work and explicitly resume when ready.") : restored;
        });
    }
}
