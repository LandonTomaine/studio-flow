using System.Text.Json;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.PublishStory;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Infrastructure.Processes;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Git;

public sealed partial class DeliveryRepository(Checkout checkout, IEntraAccess auth, AzureQueries api) : IDeliveryRepository, IStoryPublisher
{
    internal delegate Task<CommandResult> Transport(string[] args, string path, IReadOnlyDictionary<string, string> settings, CancellationToken ct);
    internal Transport Git { get; init; } = (args, path, settings, ct) => Command.Run("git", args, path, ct, 45, settings);

    internal static (string Name, string Url) Repo(Workspace project, string remote)
    {
        var scope = project.Map.Scope;
        var stem = scope.Url + "/_git/";
        var ssh = $"git@ssh.dev.azure.com:v3/{scope.Organization}/{scope.Project}/";
        var name = remote.StartsWith(stem, StringComparison.OrdinalIgnoreCase) ? remote[stem.Length..]
            : remote.StartsWith(ssh, StringComparison.OrdinalIgnoreCase) ? remote[ssh.Length..] : "";
        name = Uri.UnescapeDataString(name.TrimEnd('/'));
        if (name is "" or "." or ".." || name.IndexOfAny(['/', '\\', '?', '#']) >= 0)
        {
            throw new FlowException("Use an exact Azure Repos target in the configured organization and project.");
        }

        return (name, $"{scope.Url}/_apis/git/repositories/{Uri.EscapeDataString(name)}");
    }

    private async Task<CommandResult> ReadRemote(Workspace project, Run run, CancellationToken ct, params string[] args)
    {
        _ = Repo(project, run.Remote); // Validate the remote before requesting access.
        var path = project.TargetPath(run.Target);
        if (await checkout.Origin(path, ct) != run.Remote)
        {
            throw new FlowException("Target origin changed. Check the original repository.");
        }

        var remote = run.Remote;
        if (!remote.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            remote = $"{project.Map.Scope.Url}/_git/{Uri.EscapeDataString(Repo(project, remote).Name)}";
        }

        if (args[0] == "push")
        {
            path = run.Worktree;
            var mappings = await Checkout.Run(path, ct, "config", "--null", "--get-regexp", @"^url\..*\.pushinsteadof$");
            if (mappings.Code is not (0 or 1) || mappings.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                    .Any(x => !x.Contains('\n') || remote.StartsWith(x[(x.IndexOf('\n') + 1)..], StringComparison.Ordinal)) ||
                (await Checkout.Run(path, ct, "remote", "get-url", "--push", "--all", "origin")).Require("Check the target push URL.") != run.Remote)
            {
                throw new FlowException("The configured push target differs from the approved repository. Check Git URL mappings.");
            }
        }
        if ((await Checkout.Run(path, ct, "ls-remote", "--get-url", remote)).Require("Check the Git target.") != remote)
        {
            throw new FlowException("The Git destination has been rewritten. Check the registered repository.");
        }

        var access = await auth.Get(project.Map.Scope.Tenant, ct);
        if (string.IsNullOrWhiteSpace(access))
        {
            throw Denied();
        }
        // Always send to the verified HTTPS target, never an ambient pushurl,
        // credential helper, interactive Git prompt or SSH default identity.
        var settings = new Dictionary<string, string>
        {
            ["GIT_CONFIG_COUNT"] = "6",
            ["GIT_CONFIG_KEY_0"] = "http.extraHeader",
            ["GIT_CONFIG_VALUE_0"] = "",
            ["GIT_CONFIG_KEY_1"] = $"http.{remote}.extraHeader",
            ["GIT_CONFIG_VALUE_1"] = "",
            ["GIT_CONFIG_KEY_5"] = $"http.{remote}.extraHeader",
            ["GIT_CONFIG_VALUE_5"] = "Authorization: Bearer " + access,
            ["GIT_CONFIG_KEY_2"] = "http.followRedirects",
            ["GIT_CONFIG_VALUE_2"] = "false",
            ["GIT_CONFIG_KEY_3"] = "credential.helper",
            ["GIT_CONFIG_VALUE_3"] = "",
            ["GIT_CONFIG_KEY_4"] = "credential.interactive",
            ["GIT_CONFIG_VALUE_4"] = "false"
        };
        var index = Array.IndexOf(args, "origin");
        if (index < 0)
        {
            throw new FlowException("Expected the registered Git origin.");
        }

        args[index] = remote;
        return await Git(args, path, settings, ct);
    }

    public async Task<Evidence> Inspect(Workspace project, Run run, CancellationToken ct)
    {
        if (run.Policy is null)
        {
            return await ReadEvidence(project, run, null, ct);
        }

        var (session, actor) = await Connect(project, run, ct);
        var state = await session.ReadEvidence(project, run, actor, ct);
        if (run.Purpose == Purpose.Publish && run.Stage != Stage.Driving &&
            (state.Pr is null || state.RemoteHead != run.Head))
        {
            await session.Permissions(project.Map.Scope, actor, state.RemoteHead is null, ct);
        }

        return state;
    }

    private async Task<Evidence> ReadEvidence(Workspace project, Run run, Publisher? actor, CancellationToken ct)
    {
        string? head = null;
        bool dirty = false;
        bool exists = Directory.Exists(run.Worktree);
        if (exists)
        {
            if (await checkout.Origin(run.Worktree, ct) != run.Remote || await checkout.Branch(run.Worktree, ct) != run.Branch)
            {
                throw new FlowException("Original worktree identity does not match the recorded origin and branch.");
            }

            var common = await CommonDir(run.Worktree, ct);
            if (common != await CommonDir(project.TargetPath(run.Target), ct))
            {
                throw new FlowException("Worktree is not attached to the registered code checkout.");
            }

            head = await Head(run.Worktree, ct);
            dirty = await Dirty(run.Worktree, ct);
        }
        var source = "refs/heads/" + run.Branch;
        var refs = await ReadRemote(project, run, ct, "ls-remote", "--heads", "origin", source);
        var remote = ExactHead(refs, source);
        if (remote is not null && exists && remote != head &&
            (await Checkout.Run(run.Worktree, ct, "merge-base", "--is-ancestor", remote, "HEAD")).Code != 0)
        {
            throw new FlowException("The remote ticket branch contains work outside this checkout. Reconcile it in Git before resuming.");
        }

        var (pr, linked) = await FindPublication(project, run, remote, ct, actor?.Repo, actor?.User);
        if (actor is not null && remote is not null && (pr is null || run.Purpose == Purpose.Publish))
        {
            await VerifyBranchOwner(project.Map.Scope, actor, source, remote, ct);
        }

        return new(exists, head, remote, dirty, pr, linked) { Publisher = actor?.Fingerprint };
    }

    // ls-remote also matches ref tails. Only an empty response proves absence.
    internal static string? ExactHead(CommandResult refs, string source)
    {
        var line = refs.Require("Cannot verify the remote branch. Check Azure Repos access.");
        if (refs.Output.Length == 0)
        {
            return null;
        }

        if (refs.Output[line.Length..] is not ("" or "\n" or "\r\n") ||
            line.Split('\t') is not [var revision, var name] || name != source ||
            revision.Length is not (40 or 64) || !revision.All(char.IsAsciiHexDigit) || revision.All(c => c == '0'))
        {
            throw new FlowException("Cannot verify one exact remote branch. Check the assigned ref before resuming.");
        }

        return revision;
    }

    private static JsonElement[] VerifiedRows(JsonElement response)
    {
        var rows = response.Part("value");
        if (rows.ValueKind != JsonValueKind.Array || response.Number("count") != rows.GetArrayLength())
        {
            throw new FlowException("Azure Repos returned an incomplete list. Verify the existing PR before resuming.");
        }

        return rows.EnumerateArray().ToArray();
    }

    private static PullRequest ReadPublication(JsonElement item, Scope scope, string branch, string target, int? expectedNumber, string expectedRepo)
    {
        // A foreign or incomplete row is not proof that this branch has no PR.
        if (item.Text("sourceRefName") != "refs/heads/" + branch || item.Text("targetRefName") != "refs/heads/" + target)
        {
            throw new FlowException("PR references do not match the assigned branch and base. Check the original work.");
        }

        var repository = item.Part("repository");
        var repo = repository.Need("name");
        if (!expectedRepo.Equals(repo, StringComparison.OrdinalIgnoreCase) &&
            !(Guid.TryParse(expectedRepo, out var expected) && Guid.TryParse(repository.Text("id"), out var actual) && actual == expected))
        {
            throw new FlowException("The PR belongs to a different repository. Check the original work.");
        }

        if (item.Number("pullRequestId") is not int number || number <= 0 || (expectedNumber is not null && number != expectedNumber))
        {
            throw new FlowException("Cannot confirm the original PR number. Inspect the existing work before resuming.");
        }

        var status = item.Need("status");
        if (status is not ("active" or "completed" or "abandoned"))
        {
            throw new FlowException("The PR status is unknown. Check Azure Repos before resuming.");
        }

        return new PullRequest(repo, number, item.Need("title"), status,
            $"{scope.Url}/_git/{Uri.EscapeDataString(repo)}/pullrequest/{number}",
            item.Part("lastMergeSourceCommit").Text("commitId"));
    }

    internal async Task<(PullRequest? Pr, bool Linked)> FindPublication(Workspace project, Run run,
        string? remote, CancellationToken ct, Guid? repository = null, Guid? creator = null)
    {
        var (expectedRepo, apiRoot) = Repo(project, run.Remote);
        var source = "refs/heads/" + run.Branch;
        var scope = project.Map.Scope;
        var found = await api.Get(scope, $"{apiRoot}/pullrequests?searchCriteria.sourceRefName={Uri.EscapeDataString(source)}&searchCriteria.status=all&api-version=7.1", ct);
        var candidates = VerifiedRows(found);
        if (candidates.Length > 1)
        {
            throw new FlowException("Multiple PRs match this branch. Inspect them before resuming.");
        }

        if (candidates.Length == 0)
        {
            return (null, false);
        }

        if (repository.HasValue && (Identity(candidates[0].Part("repository")) != repository ||
            Identity(candidates[0].Part("createdBy")) != creator))
        {
            throw new FlowException("The matching PR owner or repository changed. Verify the original publication before resuming.");
        }

        var pr = ReadPublication(candidates[0], scope, run.Branch, run.Base, run.Pr?.Number, expectedRepo);
        if (pr.Status == "active" && (remote is null || pr.Revision != remote))
        {
            throw new FlowException("The open PR head and its remote branch could not be verified together. Recheck before resuming.");
        }

        var linked = await api.Get(scope, $"{apiRoot}/pullrequests/{pr.Number}/workitems?api-version=7.1", ct);
        var matches = VerifiedRows(linked).Any(i => i.Text("id") == run.Story.ToString() || i.Number("id") == run.Story);
        return (pr, matches);
    }

    public void PrepareCodexWorkspace(Run run)
    {
        // This folder is the Codex session's root, not a Git checkout owned by Studio Flow.
        // Codex creates and resumes the ticket checkout inside it.
        if (run.Thread.HasValue && !Directory.Exists(run.Worktree))
        {
            throw new FlowException("The original Codex workspace is missing. Restore it before resuming.");
        }

        if (run.PreviousRunFolder is string previous && !Directory.Exists(previous))
        {
            throw new FlowException("The earlier checkout is missing. Restore it before continuing.");
        }

        var directory = Directory.CreateDirectory(run.Worktree);
        for (DirectoryInfo? current = directory; current is not null; current = current.Parent)
        {
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new FlowException("The Codex workspace is linked to another location. Inspect it before resuming.");
            }
        }
    }

    public async Task<string> Create(Workspace project, Run run, CancellationToken ct)
    {
        string repo = project.TargetPath(run.Target);
        if (Directory.Exists(run.Worktree))
        {
            throw new FlowException("Worktree already exists. Inspect the prior run.");
        }

        var branch = "refs/heads/" + run.Base;
        var tracking = "refs/remotes/origin/" + run.Base;
        (await ReadRemote(project, run, ct, "fetch", "--no-tags", "origin", $"{branch}:{tracking}"))
            .Require("Cannot fetch the configured base branch without changing history.");
        Directory.CreateDirectory(Path.GetDirectoryName(run.Worktree)!);
        (await Checkout.Run(repo, ct, "worktree", "add", "--no-track", "-b", run.Branch, run.Worktree, tracking))
            .Require("Cannot create the isolated ticket worktree. Check existing branches and disk space.");
        if (!checkout.HasFile(run.Worktree, run.Workflow) || !checkout.CanRun(run.Worktree, run.Validate)
            || run.Policy?.Plan.Full is string full && !checkout.CanRun(run.Worktree, full))
        {
            throw new FlowException("The target branch needs its configured workflow and runnable validation command.");
        }

        return await Head(run.Worktree, ct);
    }

    private static async Task<string> CommonDir(string path, CancellationToken ct) =>
        (await Checkout.Run(path, ct, "rev-parse", "--path-format=absolute", "--git-common-dir")).Require("Cannot identify Git worktree.");

    private static async Task<string> Head(string path, CancellationToken ct) =>
        (await Checkout.Run(path, ct, "rev-parse", "--verify", "HEAD")).Require("Cannot verify the checked-out revision.");

    private static async Task<bool> Dirty(string path, CancellationToken ct) =>
        (await Checkout.Run(path, ct, "status", "--porcelain", "--untracked-files=all")).Require("Cannot read Git status.").Length > 0;

    public async Task<string?> CleanRevision(Run run, CancellationToken ct)
    {
        if (await checkout.Origin(run.Worktree, ct) != run.Remote || await checkout.Branch(run.Worktree, ct) != run.Branch
            || await Dirty(run.Worktree, ct))
        {
            return null;
        }

        return await Head(run.Worktree, ct);
    }

    public async Task<ReviewPage> Review(Workspace project, ReviewTarget target, CancellationToken ct)
    {
        var scope = project.Map.Scope;
        var (expectedRepo, apiRoot) = Repo(project, target.Remote);
        var url = $"{apiRoot}/pullrequests/{target.Number}";
        var response = await api.Get(scope, url + "?api-version=7.1", ct);
        var pr = ReadPublication(response, scope, target.Branch, target.Base, target.Number, expectedRepo);
        var revision = pr.Revision;
        if (pr.Status != "active")
        {
            return new(false, [], revision);
        }

        var data = await api.Get(scope, url + "/threads?api-version=7.1", ct);
        if (target.Plan is null)
        {
            return new(true, Comments(data, target.RunId ?? Guid.Empty), revision);
        }

        if (revision is null || revision != target.Revision)
        {
            return new(true, [], revision);
        }

        return await CurrentReview(scope, target, url, response, VerifiedRows(data), revision, ct);
    }

    public static ReviewComment[] Comments(JsonElement data, Guid runId)
    {
        var result = new List<ReviewComment>();
        foreach (var thread in VerifiedRows(data))
        {
            if (thread.Part("isDeleted").ValueKind == JsonValueKind.True || thread.Part("comments").ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var comment in thread.Rows("comments"))
            {
                var body = comment.Text("content") ?? "";
                var key = $"{thread.Number("id")}/{comment.Number("id")}/{Digest.Of(body)}";
                var deleted = comment.Part("isDeleted").ValueKind == JsonValueKind.True;
                bool system = !string.Equals(comment.Text("commentType"), "text", StringComparison.OrdinalIgnoreCase);
                bool own = body.StartsWith($"[studio-flow:{runId:D}]", StringComparison.OrdinalIgnoreCase);
                result.Add(new(key, body, deleted, system, own));
            }
        }
        return result.ToArray();
    }
}
