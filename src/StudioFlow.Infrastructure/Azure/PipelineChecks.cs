using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;

namespace StudioFlow.Infrastructure.Azure;

// Azure Repos PR validation builds the synthetic merge commit. Require both
// the current iteration's source SHA and this PR's exact merge SHA.
internal sealed class PipelineChecks(AzureQueries api)
{
    public async Task<BuildCheck> Read(Scope scope, JsonElement pr, string source, DateTimeOffset since,
        int definition, CancellationToken ct)
    {
        var branch = $"refs/pull/{pr.Number("pullRequestId")}/merge";
        string root = scope.Url + "/_apis/build/builds";
        var response = await api.Get(scope, $"{root}?definitions={definition}&branchName={Uri.EscapeDataString(branch)}" +
            "&reasonFilter=pullRequest&queryOrder=queueTimeDescending&$top=1&api-version=7.1", ct);
        if (response.Part("value").ValueKind != JsonValueKind.Array ||
            response.Number("count") != response.Part("value").GetArrayLength() || response.Number("count") > 1)
        {
            throw new FlowException($"Cannot verify the latest PR build for definition {definition}.");
        }

        if (response.Number("count") == 0)
        {
            return new(definition, 0, 0, null, CheckState.Missing);
        }

        var row = response.Rows()[0];
        string? merge = pr.Part("lastMergeCommit").Text("commitId");
        int id = row.Number("id") ?? 0;
        if (pr.Text("mergeStatus") != "succeeded" || !Guid.TryParse(pr.Part("repository").Text("id"), out var repo) ||
            !Guid.TryParse(row.Part("repository").Text("id"), out var actual) || repo == Guid.Empty || repo != actual ||
            id <= 0 || row.Part("definition").Number("id") != definition || row.Text("reason") != "pullRequest" ||
            row.Text("sourceBranch") != branch || merge is not { Length: 40 } || !merge.All(char.IsAsciiHexDigit) ||
            row.Text("sourceVersion") != merge || row.Part("deleted").ValueKind == JsonValueKind.True ||
            !DateTimeOffset.TryParse(row.Text("queueTime"), out var queued) || queued < since)
        {
            return new(definition, id, 0, null, CheckState.Stale);
        }

        var state = row.Text("status") switch
        {
            "completed" when row.Text("result") == "succeeded" => CheckState.Passed,
            "completed" when row.Text("result") == "failed" => CheckState.Failed,
            "notStarted" or "inProgress" or "postponed" => CheckState.Pending,
            _ => CheckState.Blocked
        };
        if (state != CheckState.Failed)
        {
            return new(definition, id, 1, source, state);
        }

        // Distinguish rerunning failed jobs from repeated polls of one failure.
        // Never forward logs, untrusted step names or instructions as commands.
        var timeline = await api.Get(scope, $"{root}/{id}/timeline?api-version=7.1", ct);
        int attempt = timeline.Part("records").ValueKind != JsonValueKind.Array ? 0 : timeline.Rows("records")
            .Where(t => t.Text("type") == "Task" && t.Text("state") == "completed" && t.Text("result") == "failed")
            .Select(t => t.Number("attempt") ?? 0).DefaultIfEmpty().Max();
        return new(definition, id, attempt, source, attempt > 0 ? CheckState.Failed : CheckState.Blocked);
    }
}
