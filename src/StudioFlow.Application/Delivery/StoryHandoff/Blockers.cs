using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.StoryHandoff;

public sealed partial class StoryHandoff
{
    public async Task Report(Run run, CancellationToken ct)
    {
        if (run.Policy is null || !run.AllowsStoryWrites || run.Held || run.Stage != Stage.Blocked || run.Blocker is not { } issue ||
            run.Intent is not null || run.BoardMessage is not null || run.ReviewerLocked)
        {
            return;
        }

        var marker = $"[studio-flow:{run.Id:N}:{issue}]";
        if (run.Reported.Contains(marker))
        {
            return;
        }

        try
        {
            var position = await Read(run, ct);
            if (await updates.HasComment(run.Policy.Scope, run.Story, marker, ct))
            {
                Reported(run, marker);
                return;
            }
            string link = run.Pr?.Url is string pr && pr.StartsWith(run.Policy.Scope.Url + "/_git/", StringComparison.Ordinal)
                ? pr : $"http://127.0.0.1:{port}/projects/{run.Project}/runs/{run.Id:D}";
            // Never publish a model message, a command, a token or an API error.
            string message = issue switch
            {
                Blocker.Access => "A required permission was denied or could not be confirmed. Review the original request and restore only authorized access before resuming.",
                Blocker.Validation => "A passing test receipt is missing. Check the configured test command and positive test count at the committed revision, then resume.",
                Blocker.Publication => "Publication could not be verified. Check the assigned branch and linked PR before resuming.",
                Blocker.Pipeline => "The required PR pipeline cannot complete. Check the failed job or service permissions and restore PR validation.",
                Blocker.Evidence => "Acceptance evidence is missing. Link the demo for the current source revision on the PR.",
                Blocker.Review => "Review is blocked. Inspect the outstanding review request and confirm the intended scope.",
                _ => "The local runner could not continue. Inspect the original conversation and repair the reported environment problem before resuming."
            };
            if (!Reserve(run, new(BoardAction.Comment, position.Story.Rev, marker, run.Head)))
            {
                return;
            }

            await updates.Comment(run.Policy.Scope, run.Story, position.Story.Rev, marker, message, link, ct);
            await Reconcile(runs.Get(run.Id), ct);
        }
        catch (Exception e) when (Expected(e))
        {
            Fail(run, e);
        }
    }

    private void Reported(Run run, string marker) =>
        runs.Update(run.Id, r => r.Intent != run.Intent || r.Hold != run.Hold ? r : (r with
        {
            Intent = null,
            Reported = r.Reported.Append(marker).Distinct().ToArray(),
            BoardMessage = "Verified one blocker comment on the story."
        }).Note(Now, "Board", "Verified one blocker comment on the story."));
}
