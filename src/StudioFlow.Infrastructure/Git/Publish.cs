using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Azure;

namespace StudioFlow.Infrastructure.Git;

public sealed partial class DeliveryRepository
{
    public async Task Publish(Workspace project, Run run, string proof, Func<Task> confirm, CancellationToken ct)
    {
        if (run.Publisher is null || run.Publication is not { Claimed: true, AccessDenied: false } ||
            !DispatchPolicy.HasPublicationGrant(run))
        {
            throw new FlowException("A publication turn for this tested commit is required.");
        }

        var (session, actor) = await Connect(project, run, ct);
        await session.PublishChecked(project, run, actor, proof, confirm, ct);
    }

    private async Task PublishChecked(Workspace project, Run run, Publisher actor, string proof, Func<Task> confirm, CancellationToken ct)
    {
        var scope = project.Map.Scope;
        var revision = run.Publication!.Revision;
        var source = "refs/heads/" + run.Branch;
        async Task<Evidence> InspectCandidate()
        {
            var observed = await ReadEvidence(project, run, actor, ct);
            DispatchPolicy.Verify(run, observed);
            if (!observed.WorktreeExists || observed.Dirty || observed.Head != revision ||
                observed.Pr is { Status: not "active" } ||
                observed.RemoteHead != run.Publication.Previous && observed.RemoteHead != revision)
            {
                throw new FlowException("The tested worktree, remote or linked PR changed. Inspect the original delivery.");
            }

            return observed;
        }

        var state = await InspectCandidate();
        // Only a new PR can safely include proof here. Existing descriptions
        // belong to their editors. The review check waits for current evidence.
        var evidence = state.Pr is not null || proof == "-" ? null : await EvidenceLine(run, actor, revision, proof, ct);
        await Permissions(scope, actor, state.RemoteHead is null, ct);
        if (state.RemoteHead != revision)
        {
            await confirm();
            state = await InspectCandidate();
            if (state.RemoteHead != revision)
            {
                var result = await ReadRemote(project, run, ct, "push", "--porcelain", "--no-follow-tags",
                    "--recurse-submodules=no", "origin", $"{revision}:{source}");
                if (result.Code != 0)
                {
                    throw Denied();
                }

                state = await InspectCandidate();
            }
        }
        if (state.RemoteHead != revision)
        {
            throw new FlowException("Azure Repos has not confirmed the tested revision. Check the branch.");
        }

        if (state.Pr is null)
        {
            await confirm();
            state = await InspectCandidate();
            if (state.RemoteHead != revision)
            {
                throw new FlowException("The assigned remote changed. Check the branch.");
            }

            if (state.Pr is null)
            {
                var created = await api.CreatePullRequest(scope, actor.Repo, new
                {
                    sourceRefName = source,
                    targetRefName = "refs/heads/" + run.Base,
                    title = $"Story {run.Story} · {run.Title.Replace('@', ' ').Replace('\n', ' ').Replace('\r', ' ').Trim()}",
                    description = $"Story #{run.Story} · {run.Tested!.Tests} fast tests passed at {revision}." +
                        (evidence is null ? "" : "\n\n" + evidence),
                    workItemRefs = new[] { new { id = run.Story.ToString() } }
                }, ct);
                state = await InspectCandidate();
                if (state.Pr is null || state.Pr.Number != created.Number("pullRequestId") || state.RemoteHead != revision)
                {
                    throw new FlowException("PR creation was not confirmed. Check the assigned branch and link before resuming.");
                }
            }
        }
    }

    private static async Task<string> EvidenceLine(Run run, Publisher actor, string revision, string proof, CancellationToken ct)
    {
        var file = (await Checkout.Run(run.Worktree, ct, "ls-tree", "--full-tree", revision, "--", proof)).Require("Check the demo path.");
        if (!(file.StartsWith("100644 blob ", StringComparison.Ordinal) || file.StartsWith("100755 blob ", StringComparison.Ordinal)) ||
            !file.EndsWith("\t" + proof, StringComparison.Ordinal) ||
            !int.TryParse((await Checkout.Run(run.Worktree, ct, "cat-file", "-s", $"{revision}:{proof}")).Output, out var size) || size <= 0)
        {
            throw new FlowException("Choose a committed nonempty evidence file at the tested revision.");
        }

        var link = $"{actor.Url}?path={Uri.EscapeDataString("/" + proof)}&version=GC{revision}";
        var evidence = $"Evidence {revision} {link}";
        if (Demo(evidence, revision) != link)
        {
            throw new FlowException("Check the acceptance evidence link.");
        }

        return evidence;
    }

    private async Task VerifyBranchOwner(Scope scope, Publisher actor, string source, string revision, CancellationToken ct)
    {
        var rows = VerifiedRows(await api.Get(scope, $"{scope.Url}/_apis/git/repositories/{actor.Repo}/pushes?" +
            $"searchCriteria.refName={Uri.EscapeDataString(source)}&searchCriteria.includeRefUpdates=true&$top=1&api-version=7.1", ct));
        if (rows is not [var latest] || Identity(latest.Part("pushedBy")) != actor.User ||
            latest.Part("refUpdates").ValueKind != System.Text.Json.JsonValueKind.Array ||
            !latest.Rows("refUpdates").Any(r => r.Text("name") == source && r.Text("newObjectId") == revision))
        {
            throw new FlowException("Cannot verify who pushed this ticket branch. Check the original push before resuming.");
        }
    }
}
