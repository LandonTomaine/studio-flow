using StudioFlow.Application.Delivery.WatchReviews;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.DriveRun;

// Compatibility for runs saved before Codex took ownership of Git, publication and PR checks.
public sealed partial class DriveRun
{
    private async Task<Evidence?> Inspect(Workspace project, Run run, CancellationToken ct)
    {
        try
        {
            return await repository.Inspect(project, run, ct);
        }
        catch (FlowException ex) when (ex.Denied)
        {
            // An account can fail verification before the command claims a
            // grant. Keep that denial local too, without scheduling a comment.
            Block(run.Id, ex.Message);
            return null;
        }
    }

    private async Task<TurnPlan?> PrepareLegacyTurn(Workspace project, Run run, CancellationToken ct)
    {
        var id = run.Id;
        var evidence = await Inspect(project, run, ct);
        if (evidence is null)
        {
            return null;
        }

        DispatchPolicy.Verify(run, evidence);
        var purpose = NextPurpose(run, evidence);
        if (purpose == Purpose.Publish && run.Stage == Stage.Queued && run.Publication is { Dispatch: not null } grant)
        {
            if (grant.AccessDenied)
            {
                var prior = await InspectReviewer(run, null, ct);
                if (!RecoverableReviewer(run, prior))
                {
                    throw new FlowException("Verify the original reviewer before reconciling publication.");
                }

                await authorization.Recheck(project, run, ct);
                ResolveDeniedPublication(run, evidence);
                return null;
            }
            // Explicit resume after an interrupted publish. Discover an accepted
            // PR first, then authorize only work verified to be missing.
            if (DispatchPolicy.CanWatch(run, evidence))
            {
                Remember(id, evidence);
                Watch(id);
                return null;
            }
            if (evidence.RemoteHead != grant.Previous && (grant.Claimed == false || evidence.RemoteHead != grant.Revision))
            {
                throw new FlowException("The remote changed during publication. Inspect the assigned branch.");
            }

            run = runs.Update(id, current => current.Held || current.Publication != grant ? current :
                current with { Publication = new(grant.Revision, evidence.RemoteHead) });
            if (run.Held)
            {
                return null;
            }
        }
        if (purpose == Purpose.Publish)
        {
            CheckCandidate(run, evidence);
        }

        run = Remember(id, evidence);
        if (run.Held || run.Stage == Stage.Blocked || FinishIfClosed(run))
        {
            return null;
        }

        if (run.Dispatch is null && run.ActiveTurn is null && DispatchPolicy.CanWatch(run, evidence))
        {
            Watch(id);
            return null;
        }

        // An access failure during preflight must also respect a read-only handoff.
        if (purpose == Purpose.Verify)
        {
            run = runs.Update(id, r => r.Held ? r : r with { Purpose = Purpose.Verify });
            if (run.Held)
            {
                return null;
            }

            DispatchPolicy.Verify(run, evidence);
        }
        // Reconcile before repeating any side effect. Never use an old board snapshot to start work.
        await authorization.Recheck(project, run, ct);
        if (!evidence.WorktreeExists)
        {
            run = runs.Update(id, r => r.Held ? r : (r with { Stage = Stage.Preparing })
                .Note(Now, "Git", $"Creating isolated worktree for {r.Branch}."));
            if (run.Held)
            {
                return null;
            }

            var revision = await repository.Create(project, run, ct);
            run = runs.Update(id, r => r with { BaseRevision = revision, Head = revision });
        }
        else if (run.BaseRevision is null)
        {
            run = runs.Update(id, r => r with { BaseRevision = evidence.Head });
        }

        if (run.Held)
        {
            return null;
        }

        ReviewComment[] comments = [];
        if (run.Pending.Length > 0 && purpose != Purpose.Publish)
        {
            var page = await repository.Review(project, ReviewTarget.From(run), ct);
            if (!page.Active)
            {
                Close(id);
                return null;
            }
            if (page.Revision is null || page.Revision != run.Pr?.Revision || page.Revision != run.RemoteHead)
            {
                throw new FlowException("The PR head changed while loading feedback. Check its current revision before resuming.");
            }

            if (run.Policy is not null && WatchReviews.WatchReviews.RequireCurrent(run, page)
                .Builds.Any(c => c.State == CheckState.Blocked))
            {
                Block(id, "PR validation is blocked. Check the pipeline run before resuming.", Blocker.Pipeline);
                return null;
            }
            comments = WatchReviews.WatchReviews.NewComments(run, page).Where(c => run.Pending.Contains(c.Key)).ToArray();
            if (comments.Length == 0)
            {
                if (run.Dispatch.HasValue || run.ActiveTurn is not null)
                {
                    throw new FlowException("The feedback was removed while a prior turn was pending. Confirm the original turn has stopped.");
                }

                if (!DispatchPolicy.CanWatch(run with { Pending = [] }, evidence))
                {
                    throw new FlowException("The feedback was removed. Verify the worktree and tested PR revision before resuming.");
                }

                Watch(id, feedbackRemoved: true);
                return null;
            }
        }
        return new(run, purpose, (current, ticket) => Assignment.Create(project, current, ticket, comments, evidence.Dirty));
    }

    private async Task<bool> CanPublish(Workspace project, Run run, CancellationToken ct)
    {
        if (await Inspect(project, run, ct) is not { } latest)
        {
            return false;
        }

        DispatchPolicy.Verify(run, latest);
        if (latest.Pr is { Status: not "active" })
        {
            Close(run.Id);
            return false;
        }
        CheckCandidate(run, latest);
        return true;
    }

    private Run Remember(Guid id, Evidence e) => runs.Update(id, r =>
    {
        var observed = r with
        {
            Head = e.Head,
            Publisher = r.Publisher ?? e.Publisher,
            RemoteHead = e.RemoteHead,
            Linked = e.Linked,
            Pr = e.Pr ?? r.Pr,
            ReconciliationPending = false
        };
        // Persist the block with the new evidence. A restart must not lose the revision that triggered review.
        if (!r.Held && r.Stage == Stage.Queued && r.Pending.Length > 0 && e.Pr?.Status == "active" &&
            (r.Pr?.Revision is null || r.Pr.Revision != e.Pr.Revision))
        {
            return Blocked(observed, "The PR changed after the review check. Inspect the new revision before resuming feedback.");
        }

        return observed;
    });

    private async Task ReconcileLegacy(Workspace project, Guid id, CancellationToken ct)
    {
        var run = runs.Get(id);
        if (run.Purpose == Purpose.Publish && run.Publication is { AccessDenied: true })
        {
            Block(id, PublishStory.PublishStory.SignIn, Blocker.Publication);
            return;
        }
        if (await Inspect(project, run, ct) is not { } evidence)
        {
            return;
        }

        DispatchPolicy.Verify(run, evidence);
        var previous = run;
        run = Remember(id, evidence);
        if (run.Held || FinishIfClosed(run))
        {
            return;
        }

        if (run.Policy is not null && run.Purpose != Purpose.Publish &&
            (previous.RemoteHead != evidence.RemoteHead || previous.Pr?.Number != evidence.Pr?.Number))
        {
            Block(id, "The remote changed during a local-only turn. Inspect the existing PR. No publication was authorized.");
            return;
        }
        if (DispatchPolicy.CanWatch(run, evidence))
        {
            Watch(id);
            return;
        }
        if (run.Policy is not null)
        {
            AfterLocalWork(run, evidence);
            return;
        }
        Block(id, evidence.Dirty ? "The worktree has pending changes. Review the original conversation."
            : evidence.Head != evidence.RemoteHead ? "The ticket branch has not been verified on origin."
            : evidence.Pr is null ? "No linked PR found for this branch. Inspect the existing work."
            : "Run the configured validation at the exact clean PR head in the original Codex conversation.");
    }

    private bool FinishIfClosed(Run run)
    {
        if (run.Pr is null || run.Pr.Status == "active")
        {
            return false;
        }

        Close(run.Id);
        return true;
    }
    private void Close(Guid id) => runs.Update(id, r => (r with
    {
        Stage = Stage.Closed,
        NextPoll = null,
        ActiveTurn = null,
        Pending = [],
        Message = "No further checks."
    }).Note(Now, "Review", "PR closed. Polling stopped."));

    private void Watch(Guid id, bool feedbackRemoved = false) =>
        runs.Update(id, r => r.Held ? r : Watching(r, feedbackRemoved));

    private Run Watching(Run r, bool feedbackRemoved = false) => (r with
    {
        Stage = Stage.Watching,
        NextPoll = Now.Add(WatchReviews.WatchReviews.Interval),
        Message = null,
        PollError = null,
        ActiveTurn = null,
        Dispatch = null,
        Handled = feedbackRemoved ? r.Handled : r.Handled.Union(r.Pending).ToArray(),
        Pending = []
    }).Note(Now, "Review", "Linked PR and tested revision verified. Waiting for the five-minute check.");
}
