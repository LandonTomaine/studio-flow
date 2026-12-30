using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Git;

public sealed partial class DeliveryRepository
{
    public async Task<bool> RemoveMergedWorktree(Workspace project, Run run, RequiredReview review, CancellationToken ct)
    {
        var (pull, target, _) = review;
        if (run is not { CodexDelivery: true, Stage: Stage.Closed, Held: false, Pr.Status: "completed" } ||
            pull.Status != "completed" || pull.Revision is null || !run.Reported.Contains(pull.Url, StringComparer.OrdinalIgnoreCase) ||
            !project.Map.Targets.Contains(target) || run.Policy?.Scope != project.Map.Scope)
        {
            return false;
        }

        try
        {
            var folder = LocalFiles.Under(run.Worktree, run.CheckoutFolder(target.Name));
            if (!Directory.Exists(folder))
            {
                return !File.Exists(folder);
            }

            var repo = project.TargetPath(target.Name);
            if (!await IsCleanMergedCheckout(folder, repo, review, ct))
            {
                return false;
            }

            // Move within the run first. A late write to the original path cannot be removed with this checkout.
            var holding = LocalFiles.Under(run.Worktree, Run.RetainedFolder(target.Name));
            if (Path.Exists(holding))
            {
                return false;
            }

            var move = await Git(["worktree", "move", "--", folder, holding], repo, new Dictionary<string, string>(), ct);
            if (move.Code != 0 || !await IsCleanMergedCheckout(holding, repo, review, ct))
            {
                return false;
            }

            // Git performs the final lock and dirty checks. Keep the branch and receipt.
            return (await Checkout.Run(repo, ct, "worktree", "remove", "--", holding)).Code == 0;
        }
        catch (Exception ex) when (ex is FlowException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private async Task<bool> IsCleanMergedCheckout(string folder, string repo, RequiredReview review, CancellationToken ct)
    {
        if (!File.Exists(Path.Join(folder, ".git")) || LinkedPath(folder) || LinkedPath(repo) ||
            await checkout.Origin(repo, ct) != review.Target.Remote || await CommonDir(folder, ct) != await CommonDir(repo, ct) ||
            await checkout.Branch(folder, ct) != review.Branch || await Head(folder, ct) != review.Pull.Revision)
        {
            return false;
        }

        // Status normally hides ignored files and paths marked assume-unchanged or skip-worktree.
        var entries = await Checkout.Run(folder, ct, "ls-files", "-v", "-z");
        if (entries.Code != 0 || entries.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Any(line => !line.StartsWith("H ", StringComparison.Ordinal)))
        {
            return false;
        }
        var status = await Checkout.Run(folder, ct, "status", "--porcelain", "--untracked-files=all",
            "--ignored=matching", "--ignore-submodules=none");
        return status.Code == 0 && status.Output.Length == 0 && !ContainsLink(folder);
    }

    private static bool LinkedPath(string folder)
    {
        for (DirectoryInfo? dir = new(folder); dir is not null; dir = dir.Parent)
        {
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsLink(string folder)
    {
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                entry is DirectoryInfo child && ContainsLink(child.FullName))
            {
                return true;
            }
        }
        return false;
    }
}
