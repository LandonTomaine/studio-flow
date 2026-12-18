using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.DriveRun;

public static class DispatchPolicy
{
    public static Run? Next(IReadOnlyList<Run> runs)
    {
        var stop = runs.FirstOrDefault(r => r.ContinuedIn is null && r.Held && r.Interruption == Interruption.Pending);
        if (stop is not null)
        {
            return stop;
        }

        var verify = runs.FirstOrDefault(r => r.ContinuedIn is null && r.ReviewerLocked && (r.CheckReviewer || r.Stage != Stage.Blocked || r.NeedsInitialTurnCheck));
        if (verify is not null)
        {
            return verify;
        }
        // Recovery may have cleared the active dispatch before an independent
        // reviewer check failed. Only an explicit check or resume can release it.
        if (runs.Any(r => r.ContinuedIn is null && r.HoldsSlot))
        {
            return null;
        }

        return runs.Where(r => r.ContinuedIn is null && !r.Held && !r.ReviewerLocked && (r.InFlight || r.Stage == Stage.Queued))
            .OrderByDescending(r => r.InFlight).ThenBy(r => r.Sequence).ThenBy(r => r.Created).FirstOrDefault();
    }

    public static bool HasPublicationGrant(Run run) =>
        !run.CodexDelivery && run.Stage == Stage.Driving && run.Purpose == Purpose.Publish && !run.Held && !run.PermissionStopped &&
        run.Publication is { Dispatch: Guid dispatch, AccessDenied: false } grant && dispatch != Guid.Empty && dispatch == run.Dispatch &&
        grant.Revision == run.Head && grant.Previous == run.RemoteHead && run.LocalPassed &&
        (run.Pending.Length == 0 || run.ReviewedWithFreshTest);

    public static bool CanWatch(Run run, Evidence evidence) =>
        run.Thread.HasValue && evidence is { WorktreeExists: true, Dirty: false, Pr.Status: "active", Linked: true }
        && evidence.Head is not null && evidence.Head == evidence.RemoteHead && evidence.Pr.Revision == evidence.Head
        && run.LocalPassed && run.Head == evidence.Head
        && (run.Policy is null || run.Publication is { Dispatch: not null, Claimed: not false } grant && grant.Revision == evidence.Head)
        && (run.Pending.Length == 0 || run.ReviewedWithFreshTest);

    public static void Verify(Run run, Evidence evidence)
    {
        if (run.Purpose == Purpose.Verify &&
            (run.Thread is null || run.Pending.Length != 0 || run.Pr is null || !run.Linked ||
             run.Head is null || run.Head != run.RemoteHead || run.Head != run.Pr.Revision ||
             !evidence.WorktreeExists || evidence.Dirty || !evidence.Linked || evidence.Head != run.Head ||
             evidence.RemoteHead != run.Head || evidence.Pr?.Revision != run.Head))
        {
            throw new FlowException("Verification requires the same clean checkout and linked PR revision. Check the original delivery before resuming.");
        }

        if (!evidence.WorktreeExists && (run.Thread.HasValue || run.BaseRevision is not null
            || evidence.RemoteHead is not null || evidence.Pr is not null))
        {
            throw new FlowException("The original worktree is missing. Reconcile existing work before resuming.");
        }

        if (run.Pr is not null && evidence.Pr?.Number != run.Pr.Number)
        {
            throw new FlowException("The original PR cannot be verified. Do not create another PR.");
        }

        if (evidence.Pr?.Status == "active" && !evidence.Linked)
        {
            throw new FlowException("The existing PR must be linked to the reviewed story. Check its links before resuming.");
        }

        if (run.Thread is null && (evidence.Pr is not null || evidence.RemoteHead is not null || evidence.Dirty))
        {
            throw new FlowException("Unexpected existing work without its original thread. Check the run before proceeding.");
        }
    }
}
