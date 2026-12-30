using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery.StoryHandoff;
using StudioFlow.Application.Projects;

namespace StudioFlow.Infrastructure.Azure;

public sealed partial class StoryUpdates(AzureQueries api) : IStoryUpdates
{
    [GeneratedRegex(@"^WEF_[a-fA-F0-9]{32}_Kanban\.Column\z", RegexOptions.CultureInvariant)]
    private static partial Regex TeamColumn();

    public Task ToBuild(Scope scope, Position current, CancellationToken ct)
    {
        var story = current.Story;
        if (!story.Deliverable || story.Id <= 0 || story.Rev <= 0 || string.IsNullOrWhiteSpace(story.Column) ||
            story.Column == "Build" || !TeamColumn().IsMatch(current.Board.Field) ||
            current.Board.DeliveryColumns(story.Type)?.Build.StateFor(story.Type) is not { Length: > 0 } state)
        {
            throw new FlowException("Check the ticket revision and the selected team's Build mapping.");
        }

        string column = "/fields/" + current.Board.Field;
        var patch = new List<object>
        {
            new { op = "test", path = "/rev", value = story.Rev },
            new { op = "test", path = column, value = story.Column }
        };
        if (story.State != state)
        {
            patch.Add(new { op = "add", path = "/fields/System.State", value = state });
        }
        patch.Add(new { op = "add", path = column, value = "Build" });
        return api.PatchStory(scope, story.Id, [.. patch], ct);
    }

    public Task ToValidate(Scope scope, Position current, CancellationToken ct)
    {
        var story = current.Story;
        if (story is not { Id: > 0, Rev: > 0, Column: "Build", Type: "User Story" } ||
            !TeamColumn().IsMatch(current.Board.Field))
        {
            throw new FlowException("The Build column field or story revision is invalid.");
        }

        string column = "/fields/" + current.Board.Field;
        return api.PatchStory(scope, story.Id, [
            new { op = "test", path = "/rev", value = story.Rev },
            new { op = "test", path = column, value = "Build" },
            new { op = "add", path = column, value = "Validate" }
        ], ct);
    }

    public Task Comment(Scope scope, int story, int rev, string marker, string message, string link, CancellationToken ct)
    {
        if (story <= 0 || rev <= 0)
        {
            throw new FlowException("Check the story revision before posting a blocker.");
        }

        var value = $"Studio Flow blocked. {WebUtility.HtmlEncode(message)} " +
            $"<a href=\"{WebUtility.HtmlEncode(link)}\">Open {(link.StartsWith("https://", StringComparison.Ordinal) ? "PR" : "local run")}</a> " +
            WebUtility.HtmlEncode(marker);
        return api.PatchStory(scope, story, [
            new { op = "test", path = "/rev", value = rev },
            new { op = "add", path = "/fields/System.History", value }
        ], ct);
    }

    public async Task<bool> HasComment(Scope scope, int story, string marker, CancellationToken ct)
    {
        for (int skip = 0; skip < 10_000; skip += 200)
        {
            var history = await api.Get(scope, $"{scope.Url}/_apis/wit/workitems/{story}/updates?$top=200&$skip={skip}&api-version=7.1", ct);
            if (history.Part("value").ValueKind != JsonValueKind.Array ||
                history.Number("count") != history.Part("value").GetArrayLength())
            {
                throw new FlowException("Cannot verify the story's blocker history. No comment was sent.");
            }

            foreach (var update in history.Rows())
            {
                if (update.Number("workItemId") != story)
                {
                    throw new FlowException("The story history returned an unrelated update.");
                }

                var value = update.Part("fields").Part("System.History").Text("newValue");
                if (value?.Contains(marker, StringComparison.Ordinal) == true)
                {
                    return true;
                }
            }
            if (history.Number("count") < 200)
            {
                return false;
            }
        }
        throw new FlowException("Incomplete story history. Verify any previous blocker comment before resuming.");
    }
}
