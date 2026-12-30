using System.Globalization;
using System.Text;
using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Git;

namespace StudioFlow.Infrastructure.Storage;

public sealed record ReportedPullRequest(int Number, string Url)
{
    public ReportedPullRequest[] Additional { get; init; } = [];
    internal Target? Target { get; init; }
    internal string? Branch { get; init; }
    internal string? Base { get; init; }
    internal string? Revision { get; init; }

    private static ReportedPullRequest? Link(Workspace project, string url)
    {
        foreach (var target in project.Map.Targets)
        {
            var (name, _) = DeliveryRepository.Repo(project, target.Remote);
            var prefix = $"{project.Map.Scope.Url}/_git/{Uri.EscapeDataString(name)}/pullrequest/";
            if (url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(url.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
                number > 0 && url.Length < 2048)
            {
                return new(number, prefix + number.ToString(CultureInfo.InvariantCulture)) { Target = target };
            }
        }
        return null;
    }

    private static bool MatchesState(string? result, Run run) => result switch
    {
        "waiting" => true,
        "ready" => run.CodexReport == DeliveryReport.Ready,
        "blocked" => !run.WaitingForDelivery,
        _ => false
    };

    public static ReportedPullRequest? Read(LocalFiles files, Workspace workspace, Run? run)
    {
        // A scoped link is useful even when a later permission or environment check stopped the run.
        // Only an explicit wait report can enable feedback actions.
        if (run is not { CodexDelivery: true, UnconfirmedTurn: false } ||
            !(run.Stage == Stage.Blocked || run is { Stage: Stage.Closed, Pr.Status: "completed" }) ||
            run.CodexReport == DeliveryReport.WaitingPublish || run.Project != workspace.Key ||
            run.Policy?.Scope != workspace.Map.Scope ||
            !workspace.Map.Targets.Any(t => t.Name == run.Target && t.Remote == run.Remote))
        {
            return null;
        }

        return ReadReceipt(files, workspace, run);
    }

    internal static ReportedPullRequest? ReadReceipt(LocalFiles? files, Workspace workspace, Run run,
        string? branch = null, string? revision = null)
    {
        try
        {
            if (!Directory.Exists(run.Worktree) || File.GetAttributes(run.Worktree).HasFlag(FileAttributes.ReparsePoint))
            {
                return null;
            }

            var path = files?.PathFor($"worktrees/{run.Id:N}/delivery-receipt.json")
                ?? LocalFiles.Under(run.Worktree, "delivery-receipt.json");
            if (Path.GetDirectoryName(path) != run.Worktree || !File.Exists(path))
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 16_384)
            {
                return null;
            }
            // Read a bounded snapshot of this run's receipt, not chat text or arbitrary links.
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            // Windows PowerShell can prefix UTF-8 output with a byte order mark.
            var preamble = Encoding.UTF8.Preamble;
            var offset = bytes.AsSpan().StartsWith(preamble) ? preamble.Length : 0;
            using var document = JsonDocument.Parse(bytes.AsMemory(offset), new JsonDocumentOptions { AllowDuplicateProperties = false });
            var receipt = document.RootElement;
            if (receipt.ValueKind != JsonValueKind.Object ||
                !Guid.TryParse(receipt.Text("run"), out var id) || id != run.Id ||
                receipt.Number("story") != run.Story ||
                (branch is null ? !MatchesState(receipt.Text("result"), run) :
                    (receipt.Text("result") is not (null or "ready") && !(run.Merged && receipt.Text("result") == "waiting")) ||
                    receipt.Text("branch") != branch ||
                    receipt.Text("base") != run.Base || receipt.Text("commit") != revision) ||
                !Guid.TryParse(receipt.Text("dispatch"), out var dispatch) || dispatch == Guid.Empty ||
                run.CompletedDispatch is Guid completed && completed != dispatch ||
                run.Review is { } review && review.Dispatch != dispatch ||
                receipt.Text("repo") is not string remote || receipt.Text("pr") is not { Length: < 2048 } url)
            {
                return null;
            }

            var (name, _) = DeliveryRepository.Repo(workspace, run.Remote);
            if (!DeliveryRepository.Repo(workspace, remote).Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (Link(workspace, url) is not { } primary || primary.Target?.Remote != run.Remote)
            {
                return null;
            }

            // A feedback turn cannot drop another required PR or point outside the registered repos.
            var required = new Dictionary<string, ReportedPullRequest>(StringComparer.OrdinalIgnoreCase);
            var extra = receipt.Part("additionalPrs");
            if (extra.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Array))
            {
                return null;
            }

            var urls = extra.ValueKind == JsonValueKind.Array ? extra.EnumerateArray().Select(e => e.GetString()) : [];
            foreach (var value in run.Reported.Concat(urls))
            {
                if (value is null || Link(workspace, value) is not { } link)
                {
                    return null;
                }
                if (!link.Url.Equals(primary.Url, StringComparison.OrdinalIgnoreCase))
                {
                    required[link.Url] = link;
                }
            }

            return primary with
            {
                Additional = [.. required.Values],
                Branch = receipt.Text("branch"),
                Base = receipt.Text("base"),
                Revision = receipt.Text("commit")
            };
        }
        catch (Exception e) when (e is FlowException or IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
