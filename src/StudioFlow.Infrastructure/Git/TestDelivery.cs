using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Git;

public sealed partial class DeliveryRepository
{
    public async Task<string> TestDelivery(Workspace project, Target target, Run? run, string folder,
        int pr, string revision, CancellationToken ct)
    {
        var root = run?.Worktree ?? project.TargetPath(target.Name);
        var relative = Path.GetRelativePath(root, folder);
        if (relative != "." && (run is null || LocalFiles.Under(root, relative) != folder))
        {
            throw new FlowException("Run check-delivery in the original ticket checkout.");
        }

        var branch = await checkout.Branch(folder, ct);
        async Task Verify()
        {
            if (await checkout.Origin(folder, ct) != target.Remote || string.IsNullOrWhiteSpace(branch) || branch == target.Branch ||
                await checkout.Branch(folder, ct) != branch || await Head(folder, ct) != revision || await Dirty(folder, ct))
            {
                throw new FlowException("Use the clean ticket branch at the exact PR commit.");
            }

            if (run is not null && ReportedPullRequest.ReadReceipt(null, project, run, branch, revision)?.Number != pr)
            {
                throw new FlowException("The completed run receipt must match this PR, branch and commit.");
            }
        }

        await Verify();
        await RepoChecks.Test(folder, target.Validate, ct);
        await Verify();
        if (target.Delivery?.Full is { } full && full != target.Validate)
        {
            await RepoChecks.Test(folder, full, ct);
            await Verify();
        }
        return branch;
    }
}
