using System.Text.Json;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Git;

public sealed partial class DeliveryRepository
{
    public string[] RequiredPrUrls(Workspace project, Run run)
    {
        if (run.CompletedDispatch is null || ReportedPullRequest.ReadReceipt(null, project, run) is not { } link)
        {
            return run.Reported;
        }

        return [link.Url, .. link.Additional.Select(pr => pr.Url)];
    }

    public async Task<RequiredReview[]> ReportedReviews(Workspace project, Run run, CancellationToken ct)
    {
        var link = ReportedPullRequest.ReadReceipt(null, project, run);
        if (!run.CanCheckPrFeedback || run.CompletedDispatch is null || link is null ||
            link.Base != run.Base || string.IsNullOrWhiteSpace(link.Branch) || link.Branch == run.Base ||
            link.Revision is not { Length: 40 or 64 } revision || !revision.All(char.IsAsciiHexDigit) || revision.All(c => c == '0'))
        {
            return [];
        }

        var results = new List<RequiredReview> { await CheckLinkedPr(api, project, run.Story, link, ct) };
        foreach (var additional in link.Additional)
        {
            results.Add(await CheckLinkedPr(api, project, run.Story, additional, ct));
        }
        return [.. results];
    }

    private static bool VerifiedMerge(JsonElement data, PullRequest pr, string? tested)
    {
        static bool Commit(string? value) => value is { Length: 40 or 64 } && value.All(char.IsAsciiHexDigit) && value.Any(c => c != '0');

        return pr.Status == "completed" && data.Text("mergeStatus") == "succeeded" &&
            Commit(data.Part("lastMergeCommit").Text("commitId")) && Commit(pr.Revision) &&
            (tested is null || pr.Revision == tested);
    }

    internal static async Task<RequiredReview> CheckLinkedPr(AzureQueries api, Workspace project, int story,
        ReportedPullRequest link, CancellationToken ct)
    {
        var scope = project.Map.Scope;
        var target = link.Target ?? throw new FlowException("Check the reported repository.");
        var (name, root) = Repo(project, target.Remote);
        var endpoint = $"{root}/pullrequests/{link.Number}";
        var data = await api.Get(scope, endpoint + "?api-version=7.1", ct);
        const string heads = "refs/heads/";
        if (data.Text("sourceRefName") is not string source ||
            !source.StartsWith(heads, StringComparison.Ordinal) || source.Length <= heads.Length ||
            source == heads + target.Branch ||
            !scope.Project.Equals(data.Part("repository").Part("project").Text("name"), StringComparison.OrdinalIgnoreCase))
        {
            throw new FlowException("The reported PR is outside this project or has an unexpected source.");
        }
        var pr = ReadPublication(data, scope, link.Branch ?? source[heads.Length..], target.Branch, link.Number, name);
        if (pr.Status == "completed" && !VerifiedMerge(data, pr, link.Revision))
        {
            throw new FlowException("Cannot confirm the merge of the reported revision. Check the PR head in Azure Repos.");
        }

        var items = VerifiedRows(await api.Get(scope, endpoint + "/workitems?api-version=7.1", ct));
        if (!items.Any(i => i.Number("id") == story || i.Text("id") == story.ToString()))
        {
            throw new FlowException("This PR is not linked to the queued ticket. Check its work item link.");
        }
        return new(pr, target, source[heads.Length..]);
    }
}
