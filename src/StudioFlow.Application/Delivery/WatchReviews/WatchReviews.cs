using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.WatchReviews;

public sealed partial class WatchReviews(IRuns runs, IProjects projects, IDeliveryRepository repository, TimeProvider clock,
    StoryHandoff.StoryHandoff? board = null)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    public static ReviewComment[] NewComments(Run run, ReviewPage page)
    {
        var items = page.Comments.Where(c => !c.Deleted && !c.System && !c.Own && !string.IsNullOrWhiteSpace(c.Body));
        if (run.Policy is { } policy)
        {
            var checks = RequireCurrent(run, page);
            var failed = checks.Builds.Where(b => b.State == CheckState.Failed && b.Revision == page.Revision &&
                b.Build > 0 && b.Attempt > 0 && policy.Plan.Definitions().Contains(b.Definition))
                .Select(b => new ReviewComment(b.Key, $"PR build {b.Build}, definition {b.Definition}, attempt {b.Attempt} failed. " +
                    $"Inspect the failed check at {policy.Scope.Url}/_build/results?buildId={b.Build}. Fix only ticket-related failures."));
            items = items.Concat(failed);
        }
        return items.Where(c => !run.Handled.Contains(c.Key)).DistinctBy(c => c.Key).ToArray();
    }

    internal static PrChecks RequireCurrent(Run run, ReviewPage page)
    {
        if (page.Checks is not { } checks || checks.Revision != page.Revision ||
            checks.Revision != run.Pr?.Revision || !checks.Linked)
        {
            throw new FlowException("Cannot confirm the original story link and current PR checks. Check Azure Repos access.");
        }

        var required = run.Policy!.Plan.Definitions();
        if (checks.Builds.Length != required.Length || required.Any(id => checks.Builds.Count(b => b.Definition == id) != 1))
        {
            throw new FlowException("A required PR build is missing or ambiguous. Verify the configured definitions.");
        }

        if (checks.Builds.Any(b => b.State is CheckState.Failed or CheckState.Passed &&
            (b.Revision != checks.Revision || b.Attempt <= 0 || b.Build <= 0)))
        {
            throw new FlowException("Check results cannot be tied to the current PR revision and attempt.");
        }

        return checks;
    }

    private static bool Eligible(Run r) => !r.CodexDelivery && !r.Held && !r.ReviewerLocked && r.Stage == Stage.Watching &&
        (r.Policy is null || r.AllowsStoryWrites) &&
        r.Pr?.Status == "active" && r.Intent is null && !r.PermissionStopped && !r.AwaitingPermission &&
        r.Thread.HasValue && !r.ThreadUncertain && r.Dispatch is null && r.ActiveTurn is null && !r.UnconfirmedTurn;

    public async Task CheckUpdate(Guid id, CancellationToken ct)
    {
        var run = runs.Get(id);
        if (board is null || run.CodexDelivery || run.Intent is null || !run.Held && run.Stage != Stage.Blocked)
        {
            throw new FlowException("This run has no interrupted story update to check.");
        }

        await board.Reconcile(run, ct, manual: true);
    }

    public async Task Recover(CancellationToken ct)
    {
        if (board is null)
        {
            return;
        }

        foreach (var run in runs.List().Where(r => r is { CodexDelivery: false, Policy: not null, Intent: not null, Held: false }))
        {
            await board.Reconcile(run, ct);
        }
    }

    public async Task Poll(CancellationToken ct)
    {
        foreach (var run in runs.List())
        {
            if (run.Held || run.ReviewerLocked || run.Intent is not null)
            {
                continue;
            }

            if (run.CodexDelivery)
            {
                if (run.ContinuedIn is null && run.CanCheckPrFeedback && !(run.NextPoll > clock.GetUtcNow()))
                {
                    await CheckMerges(run, ct);
                }
                continue;
            }

            if (run.Stage == Stage.Blocked && run.AllowsStoryWrites && run.Blocker is not null && board is not null)
            {
                await board.Report(run, ct);
                continue;
            }
            if (!Eligible(run) || run.NextPoll > clock.GetUtcNow())
            {
                continue;
            }

            try
            {
                var project = projects.Get(run.Project);
                if (run.Policy is { } policy && project.Map.Scope != policy.Scope)
                {
                    throw new FlowException("The configured team changed. Verify the original scope before checking the PR.");
                }

                var page = await repository.Review(project, ReviewTarget.From(run), ct);
                var now = clock.GetUtcNow();
                var saved = runs.Update(run.Id, prior =>
                    !Eligible(prior) || prior.NextPoll > now || prior.Pr != run.Pr ? prior : Observe(prior, page, now));
                if (board is not null && saved.ReadyForHandoff)
                {
                    if (saved.VerifiedHandoff)
                    {
                        await board.Refresh(saved, ct);
                    }
                    else
                    {
                        await board.Advance(project, saved, ct);
                    }
                }
            }
            catch (Exception ex) when (ex is FlowException or System.Text.Json.JsonException or InvalidOperationException
                or KeyNotFoundException or FormatException or OverflowException or IOException)
            {
                var now = clock.GetUtcNow();
                string reason = ex is FlowException ? ex.Message : "Cannot verify the latest review response. Check access and the current PR.";
                runs.Update(run.Id, r => !Eligible(r) ? r : r.Policy is not null && ex is FlowException { Denied: true }
                    ? Stop(r, now, reason, Blocker.Access) : r with { NextPoll = now.Add(Interval), Checks = null, PollError = reason });
            }
        }
    }

    private static Run Observe(Run prior, ReviewPage page, DateTimeOffset now)
    {
        var refreshed = prior with { LastPoll = now, PollError = null, NextPoll = now.Add(Interval), Checks = null };
        if (!page.Active)
        {
            return (refreshed with { Stage = Stage.Closed, NextPoll = null, Pr = prior.Pr! with { Status = "closed" } })
                .Note(now, "Review", "PR closed. Polling stopped.");
        }

        if (string.IsNullOrWhiteSpace(page.Revision) || page.Revision != prior.Pr!.Revision)
        {
            return Stop(refreshed with { RemoteHead = page.Revision, Pr = prior.Pr! with { Revision = page.Revision } }, now,
                "The PR revision changed outside this run. Check the remote branch and validate its current revision before resuming.");
        }

        if (prior.Policy is not null)
        {
            var checks = RequireCurrent(prior, page);
            refreshed = refreshed with { Checks = checks };
            if (checks.Builds.Any(c => c.State == CheckState.Blocked))
            {
                return Stop(refreshed, now, "PR validation is blocked. Check the pipeline run and permissions before resuming.", Blocker.Pipeline);
            }
        }
        var feedback = NewComments(prior, page);
        if (feedback.Length == 0)
        {
            return refreshed;
        }

        return (refreshed with
        {
            Stage = Stage.Queued,
            Purpose = Purpose.Feedback,
            ReviewedWithFreshTest = false,
            Pending = feedback.Select(f => f.Key).ToArray()
        }).Note(now, "Review", $"Found {feedback.Length} new review or build issue(s). Waiting for the original session.");
    }

    private static Run Stop(Run run, DateTimeOffset now, string message, Blocker? cause = null) =>
        (run with
        {
            Stage = Stage.Blocked,
            NextPoll = null,
            Message = message,
            Blocker = run.Purpose == Purpose.Verify ? null : cause,
            BoardMessage = null
        }).Note(now, "Review", message);
}
