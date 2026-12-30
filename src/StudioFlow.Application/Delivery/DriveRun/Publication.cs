using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.DriveRun;

public sealed partial class DriveRun
{
    // A completed turn can outlive the local process. Read its identity before
    // reconciling the remote result. Never infer completion from a PR alone.
    private async Task RecoverLegacyTurn(Run run, CancellationToken ct)
    {
        if (run.PermissionStopped || run.AwaitingPermission || !run.Thread.HasValue || run.Intent is not null)
        {
            throw new FlowException("Inspect the original permission request, thread and board before resuming.");
        }

        var project = projects.Get(run.Project);
        await using (var connection = conversations.Create())
        {
            var original = await connection.Connect(run, ct);
            if (original.Id != run.Thread || original.Busy || original.Status != "completed" ||
                string.IsNullOrWhiteSpace(original.LastTurn) ||
                (run.Dispatch.HasValue ? !original.Ours : original.LastTurn != run.LastTurn))
            {
                throw new FlowException("The prior turn is not confirmed complete on the original thread. Check Codex before resuming.");
            }

            if (!RecoverableReviewer(run, original))
            {
                throw new FlowException("Check the original Codex reviewer before reconciling the previous turn.");
            }

            if (run.Dispatch.HasValue)
            {
                FinishTurn(run.Id, original.LastTurn, true);
            }
        }
        if (run.ReviewerLocked)
        {
            await RestoreReviewer(run.Id, recovering: false, ct);
        }

        var current = runs.Get(run.Id);
        if (current.Held)
        {
            return;
        }

        await authorization.Recheck(project, current, ct);
        if (current.Stage == Stage.Preparing && current.ReconciliationPending)
        {
            if (await Inspect(project, current, ct) is not { } evidence)
            {
                return;
            }

            DispatchPolicy.Verify(current, evidence);
            ResolveDeniedPublication(current, evidence);
        }
        else
        {
            await ReconcileLegacy(project, run.Id, ct);
        }
    }

    private void ResolveDeniedPublication(Run run, Evidence evidence)
    {
        bool overrideRequired = run.Settings?.Reviewer is Reviewer choice && choice != run.ExpectedReviewer;
        if (run.Purpose != Purpose.Publish || run.Publisher is not { Length: 64 } ||
            run.Publication is not { AccessDenied: true, Claimed: true, Dispatch: Guid dispatch } grant || dispatch == Guid.Empty ||
            (run.ReconciliationPending || overrideRequired) && (run.Review is not { Restored: true } review || review.Dispatch != dispatch) ||
            run.ReviewerLocked || string.IsNullOrWhiteSpace(run.LastTurn) ||
            run.Dispatch.HasValue || run.ActiveTurn is not null || grant.Previous != run.RemoteHead)
        {
            throw new FlowException("Check the denied publication and the original reviewer before resuming.");
        }

        if (evidence.Publisher != run.Publisher)
        {
            throw new FlowException(PublishStory.PublishStory.SignIn, denied: true);
        }

        bool published = DispatchPolicy.CanWatch(run, evidence);
        var candidate = new Publication(grant.Revision, evidence.RemoteHead);
        if (!published)
        {
            if (evidence.RemoteHead != grant.Previous && evidence.RemoteHead != grant.Revision ||
                evidence.Pr is { Status: not "active" })
            {
                throw new FlowException("The remote changed during publication. Inspect the assigned branch and PR.");
            }

            CheckCandidate(run with { Publication = candidate }, evidence);
        }

        // Persist the reconciled outcome with the slot transition. A restart
        // either repeats only these reads or sees the verified result.
        runs.Update(run.Id, current =>
        {
            if (current.Held)
            {
                return current;
            }

            if (current.Stage != run.Stage || current.ReconciliationPending != run.ReconciliationPending || current.Publication != grant ||
                current.Review != run.Review || current.ReviewerLocked || current.LastTurn != run.LastTurn)
            {
                throw new FlowException("Publication changed while checking the previous turn. Review the original run.");
            }

            var resolved = current with { ReconciliationPending = false, RemoteHead = evidence.RemoteHead };
            // Clear only the verified denial. The accepted dispatch remains consumed.
            if (published)
            {
                return Watching(resolved with { Pr = evidence.Pr, Linked = true, Publication = grant with { AccessDenied = false } });
            }

            return (resolved with { Stage = Stage.Preparing, Publication = candidate })
                .Note(Now, "Publication", "Verified the original account and remaining work. A new publication turn requires fresh native permission.");
        });
    }

    private static bool RecoverableReviewer(Run run, ThreadInfo original)
    {
        if (run.ThreadUncertain || run.ReviewerMismatch || original.Reviewer == Reviewer.Unknown)
        {
            return false;
        }

        if (run.Review is not { Restored: false } scope)
        {
            return original.ReviewerConfirmed && original.Reviewer == run.ExpectedReviewer;
        }

        // An unmodified connection confirms the original reviewer only. A sticky
        // override can enter restoration, never execution, for its own dispatch.
        if (scope.Thread != original.Id || scope.Prior != run.OriginalReviewer || scope.Dispatch == Guid.Empty ||
            run.Dispatch.HasValue && (scope.Dispatch != run.Dispatch || !original.Ours) ||
            run.ActiveTurn is not null && run.ActiveTurn != original.LastTurn ||
            run.Purpose == Purpose.Publish && run.Publication?.Dispatch != scope.Dispatch)
        {
            return false;
        }

        if (original.ReviewerConfirmed && original.Reviewer == scope.Prior)
        {
            return true;
        }

        if (scope.Prior != Reviewer.User || original.Reviewer != Reviewer.AutoReview || !original.Ours)
        {
            return false;
        }

        return run.Settings?.Reviewer == Reviewer.AutoReview ||
            run.Settings?.Reviewer is null && run.Purpose != Purpose.Feedback &&
            run.Pending.Length == 0 && run.Handled.Length == 0 && run.Pr is null && !run.Linked;
    }

    private static Purpose NextPurpose(Run run, Evidence evidence)
    {
        if (run.Purpose == Purpose.Verify)
        {
            return Purpose.Verify;
        }

        if (run.Policy is not null && run.Purpose == Purpose.Publish)
        {
            return Purpose.Publish;
        }

        if (run.Pending.Length > 0)
        {
            return Purpose.Feedback;
        }

        if (run.ModelTurns == 0)
        {
            return Purpose.Implement;
        }

        return evidence is { Dirty: false, Pr.Status: "active", Linked: true } &&
            evidence.Head is not null && evidence.Head == evidence.RemoteHead ? Purpose.Verify : Purpose.Recover;
    }

    private static void CheckCandidate(Run run, Evidence current)
    {
        if (run.Publication is not { Dispatch: null } candidate || !run.LocalPassed || !run.Thread.HasValue ||
            !current.WorktreeExists || current.Dirty || current.Head != candidate.Revision ||
            run.Head != candidate.Revision || current.RemoteHead != candidate.Previous ||
            run.Pr?.Number != current.Pr?.Number || current.Pr is not null && !current.Linked ||
            run.Pending.Length > 0 && !run.ReviewedWithFreshTest)
        {
            throw new FlowException("The tested candidate or remote changed. Verify the original branch and test receipt before publishing.");
        }
    }

    private void AfterLocalWork(Run run, Evidence observed)
    {
        if (run.Purpose == Purpose.Publish)
        {
            Block(run.Id, "Publication was not confirmed on the assigned branch and linked PR. Check the original turn and remote before resuming.",
                Blocker.Publication);
            return;
        }
        if (run.Purpose == Purpose.Verify)
        {
            Block(run.Id, "Verification cannot grant publication or change this PR. Review the current head and missing receipts.");
            return;
        }
        if (observed.Dirty || run.Head == run.BaseRevision && run.Pr is null || !run.LocalPassed ||
            run.Tested?.Turn != run.LastTurn || run.Pending.Length > 0 && !run.ReviewedWithFreshTest)
        {
            Block(run.Id, "Commit the intended change and run the configured tests alone at the clean candidate with a positive test count.",
                Blocker.Validation);
            return;
        }
        if (observed.RemoteHead == run.Head)
        {
            Block(run.Id, "The remote already contains the candidate without a verified publication receipt. Inspect the original PR.");
            return;
        }
        runs.Update(run.Id, r => r.Held || r.ReviewerLocked || r.PermissionStopped ? r : (r with
        {
            Stage = Stage.Preparing,
            Purpose = Purpose.Publish,
            Publication = new(run.Head!, observed.RemoteHead),
            Checks = null
        }).Note(Now, "Publication", "Local tests passed on the committed candidate. Rechecking before publication."));
    }
}
