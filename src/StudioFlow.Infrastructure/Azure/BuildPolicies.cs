using System.Text.Json;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.FinishSetup;

namespace StudioFlow.Infrastructure.Azure;

// The Git policy endpoint scopes project-wide and branch policies to this repository/ref.
// A valid, complete empty result is different from an unavailable policy lookup.
internal sealed class BuildPolicies(AzureQueries? api) : IBuildPolicies
{
    private const string BuildPolicy = "0609b952-1397-4640-95ec-e00a01b2c241";

    public async Task<int[]> Required(Scope scope, Target target, CancellationToken ct)
    {
        if (api is null)
        {
            throw new FlowException("Connect the project to verify its PR checks.");
        }

        var name = SetupAccess.Repository(scope, target.Remote);
        var repo = await api.Get(scope, $"{scope.Url}/_apis/git/repositories/{Uri.EscapeDataString(name)}?api-version=7.1", ct);
        if (!Guid.TryParse(repo.Text("id"), out var id) || id == Guid.Empty ||
            !string.Equals(repo.Text("name"), name, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(repo.Part("project").Text("name"), scope.Project, StringComparison.OrdinalIgnoreCase))
        {
            throw new FlowException("Azure DevOps didn’t confirm this code repo and project.");
        }

        string branch = Uri.EscapeDataString($"refs/heads/{target.Branch}");
        var url = $"{scope.Url}/_apis/git/policy/configurations?repositoryId={id:D}&refName={branch}&policyType={BuildPolicy}&api-version=7.1";
        var page = await api.Query(scope, url, null, ct, complete: true);
        const string incomplete = "Azure DevOps didn’t confirm the full list of PR checks. Check access and try again.";
        if (page.Part("value").ValueKind != JsonValueKind.Array || page.Number("count") != page.Part("value").GetArrayLength())
        {
            throw new FlowException(incomplete);
        }

        var ids = new SortedSet<int>();
        foreach (var row in page.Rows())
        {
            if (!string.Equals(row.Part("type").Text("id"), BuildPolicy, StringComparison.OrdinalIgnoreCase) ||
                row.Part("isEnabled").ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                row.Part("isBlocking").ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new FlowException(incomplete);
            }

            if (!row.Part("isEnabled").GetBoolean() || !row.Part("isBlocking").GetBoolean())
            {
                continue;
            }

            if (row.Part("settings").Number("buildDefinitionId") is not > 0)
            {
                throw new FlowException(incomplete);
            }

            ids.Add(row.Part("settings").Number("buildDefinitionId")!.Value);
        }
        return ids.ToArray();
    }
}
