using System.Globalization;
using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Git;

namespace StudioFlow.Infrastructure.Storage;

public sealed record ReportedPullRequest(int Number, string Url)
{
    private static bool MatchesState(string? result, Run run) => result switch
    {
        "waiting" => true,
        "blocked" => !run.WaitingForDelivery,
        _ => false
    };

    public static ReportedPullRequest? Read(LocalFiles files, Workspace workspace, Run? run)
    {
        // A scoped link is useful even when a later permission or environment check stopped the run.
        // Only an explicit wait report can enable feedback actions.
        if (run is not { CodexDelivery: true, Stage: Stage.Blocked, UnconfirmedTurn: false } ||
            run.CodexReport is DeliveryReport.WaitingPublish or DeliveryReport.Ready || run.Project != workspace.Key ||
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
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var receipt = document.RootElement;
            if (receipt.ValueKind != JsonValueKind.Object ||
                !Guid.TryParse(receipt.Text("run"), out var id) || id != run.Id ||
                receipt.Number("story") != run.Story ||
                (branch is null ? !MatchesState(receipt.Text("result"), run) :
                    receipt.Text("result") is not (null or "ready") || receipt.Text("branch") != branch ||
                    receipt.Text("base") != run.Base || receipt.Text("commit") != revision) ||
                !Guid.TryParse(receipt.Text("dispatch"), out var dispatch) || dispatch == Guid.Empty ||
                branch is not null && run.CompletedDispatch is Guid completed && completed != dispatch ||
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

            var prefix = $"{workspace.Map.Scope.Url}/_git/{Uri.EscapeDataString(name)}/pullrequest/";
            if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(url.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
                number <= 0)
            {
                return null;
            }

            // Construct the destination from the registered Azure scope and numeric PR.
            return new(number, prefix + number.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception e) when (e is FlowException or IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }
}
