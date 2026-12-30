using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.WatchReviews;

public sealed partial class WatchReviews
{
    // A poll can release the slot. It never schedules a model turn or advances a board column.
    private async Task CheckMerges(Run run, CancellationToken ct)
    {
        RequiredReview[] pulls = [];
        Workspace? project = null;
        string? problem = null;
        try
        {
            project = projects.Get(run.Project);
            if (run.Policy?.Scope != project.Map.Scope ||
                !project.Map.Targets.Any(t => t.Name == run.Target && t.Remote == run.Remote && t.Branch == run.Base))
            {
                throw new FlowException("The project or target changed. Check the original project before resuming.");
            }

            // Capture an existing receipt before the first network read, including after a restart.
            var required = repository.RequiredPrUrls(project, run);
            if (!required.SequenceEqual(run.Reported))
            {
                var saved = runs.Update(run.Id, current => SameReport(current, run)
                    ? current with { Reported = required } : current);
                if (!SameReport(saved, run))
                {
                    return;
                }
                run = saved;
            }
            pulls = await repository.ReportedReviews(project, run, ct);
            if (pulls.Length == 0)
            {
                problem = "No current PR receipt. Check the existing PR in Codex before resuming.";
            }
            else if (pulls.Any(p => p.Pull.Status == "abandoned"))
            {
                problem = "A required PR was abandoned. Restore it or cancel this ticket to release the queue.";
            }
        }
        catch (Exception ex) when (ex is FlowException or IOException or InvalidOperationException or
            System.Text.Json.JsonException or KeyNotFoundException or FormatException or UnauthorizedAccessException)
        {
            problem = ex is FlowException ? ex.Message : "Could not check the required PRs. Check access to Azure Repos.";
        }

        ct.ThrowIfCancellationRequested();
        var now = clock.GetUtcNow();
        var merged = false;
        var result = runs.Update(run.Id, current =>
        {
            if (!SameReport(current, run))
            {
                return current;
            }

            var checkedRun = current with
            {
                PollError = problem,
                LastPoll = now,
                NextPoll = now.AddSeconds(problem is null ? 20 : 60)
            };
            if (problem is not null || pulls.Any(pr => pr.Pull.Status != "completed"))
            {
                return checkedRun;
            }

            merged = true;
            var locations = string.Join(", ", pulls.Select(p => Run.RetainedFolder(p.Target.Name)).Distinct());
            return (checkedRun with
            {
                Stage = Stage.Closed,
                Pr = pulls[0].Pull,
                Linked = true,
                NextPoll = null,
                Message = "All required PRs merged. Verify the change, then decide when to move the ticket to Validate."
            }).Note(now, "Merge", "Required PRs merged. Queue released. Board unchanged. " +
                $"If cleanup stops, also check the run folder for {locations}.");
        });

        if (!merged || project is null)
        {
            return;
        }

        // Close the run first. Cancellation, a changed receipt or a handback must never remove work.
        foreach (var group in pulls.GroupBy(p => p.Target))
        {
            if (group.Count() == 1 && await repository.RemoveMergedWorktree(project, result, group.First(), ct))
            {
                continue;
            }

            var kept = $"Kept the {group.Key.Name} checkout. Check {run.CheckoutFolder(group.Key.Name)} " +
                $"or {Run.RetainedFolder(group.Key.Name)} in the run folder before removing it.";
            runs.Update(run.Id, r => (r with { Message = $"{r.Message} {kept}" }).Note(clock.GetUtcNow(), "Cleanup", kept));
        }
    }

    private static bool SameReport(Run current, Run run) =>
        current.CanCheckPrFeedback && current.CompletedDispatch == run.CompletedDispatch &&
        current.Thread == run.Thread && current.NextPoll == run.NextPoll;
}
