using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Delivery.PublishStory;
using StudioFlow.Application.Delivery.QueueStory;
using StudioFlow.Application.Delivery.StoryHandoff;
using StudioFlow.Application.Delivery.WatchReviews;
using StudioFlow.Application.Features.ReadFeature;
using StudioFlow.Application.Projects.CheckReadiness;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Infrastructure.Git;
using StudioFlow.Infrastructure.Processes;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

// Real local Git, Azure request generation, dispatch and run files. Neither
// transport can leave the fixture. The unscoped account is deliberately wrong.
internal sealed class PublicationFixture : HttpMessageHandler, IEntraAccess
{
    private readonly Guid project = Guid.NewGuid();
    private readonly Guid repo = Guid.NewGuid();
    private readonly Guid instance = Guid.NewGuid();
    private readonly Guid owner = Guid.NewGuid();
    private readonly Guid reviewer = Guid.NewGuid();
    private readonly HttpClient http;
    private readonly AuthorizeStory authority;
    internal DriveRun Driver => new(Host.Runs, Host, authority, Repository, Host, Host);
    internal WatchReviews Watch => new(Host.Runs, Host, Repository, Host,
        new StoryHandoff(Host.Runs, Host.Pilot, Host.Writes, Repository, authority, Host));
    internal readonly RunnerFixture Host = new();
    internal readonly IDisposable Slot;
    internal readonly DeliveryRepository Repository;
    internal readonly PublishStory CommandHandler;
    internal Run Run = null!;
    internal string? Problem;
    internal string PrStatus = "active";
    internal string? Remote;
    internal string? ListedRefs;
    internal string? Description;
    internal int Pushes;
    internal int Creates;
    internal int Updates;
    internal Action? AfterSnapshot;
    internal int Credentials;
    internal int Queries;
    internal int GitCalls;
    internal int Permissions;
    internal string Source => "refs/heads/" + Run.Branch;
    private const string Selected = "project-fixture";
    private const string Ambient = "personal-fixture";

    internal PublicationFixture()
    {
        Slot = Host.Runs.RunnerLease();
        http = new HttpClient(this, disposeHandler: false);
        Repository = new(new Checkout(), this, new AzureQueries(http, this)) { Git = GitTransport };
        authority = new AuthorizeStory(new CheckPosition(Host.Pilot, Host, Host, Host.Pilot), new CheckReadiness(Host.Pilot), new ReadFeature(Host.Pilot));
        CommandHandler = new(Host.Runs, Host, authority, Repository, Host);
    }

    public Task<string> Get(Guid tenant, CancellationToken ct)
    {
        Credentials++;
        var account = tenant == Pilot.Scope.Tenant ? Selected : Ambient;
        return Task.FromResult(Problem == "missing" ? "" : account);
    }

    public void Forget(Guid tenant) => Assert.Equal(Pilot.Scope.Tenant, tenant);

    internal async Task<string> Git(params string[] args) =>
        (await Checkout.Run(Run.Worktree, default, ["-c", "user.name=Pilot", "-c", "user.email=test@example.invalid",
            "-c", "commit.gpgSign=false", .. args])).Require("Isolated Git setup failed.");

    internal async Task Prepare(Reviewer choice = Reviewer.User)
    {
        Run = await Host.Add(new(null, null, choice));
        Directory.CreateDirectory(Run.Worktree);
        Host.Project = Host.Project with { Directories = new() { [Run.Target] = Run.Worktree } };
        await Git("init", "-q", "-b", Run.Branch);
        await Git("remote", "add", "origin", Pilot.Remote);
        await Git("config", "credential.helper", "wrong-default");
        await Git("config", $"http.{Pilot.Remote}.extraHeader", "Authorization: Bearer " + Ambient);
        await File.WriteAllTextAsync(Path.Combine(Run.Worktree, "proof.md"), "A working example");
        await Git("add", "proof.md");
        await Git("commit", "-qm", "Checked candidate");
        var head = await Git("rev-parse", "HEAD");
        var dispatch = Guid.NewGuid();
        var evidence = await Repository.Inspect(Host.Project, Run, default);
        Run = Host.Runs.Update(Run.Id, r => r with
        {
            Stage = Stage.Driving,
            Purpose = Purpose.Publish,
            Thread = Host.Original,
            OriginalReviewer = Reviewer.User,
            ActiveTurn = "publish",
            Publisher = evidence.Publisher,
            Head = head,
            Dispatch = dispatch,
            Publication = new(head, null, dispatch) { Claimed = false },
            Tested = new(r.Validate, head, Host.GetUtcNow(), true) { Tests = 2, Turn = "implement" }
        });
        Host.Runs.Beat(new(Host.GetUtcNow(), Environment.ProcessId, Run.Id));
    }

    internal Task Publish(Guid? thread = null, string proof = "proof.md") =>
        CommandHandler.Handle(Run.Id, Run.Dispatch!.Value, thread ?? Host.Original, Run.Worktree, proof, default);

    private async Task<CommandResult> GitTransport(string[] args, string path, IReadOnlyDictionary<string, string> settings, CancellationToken ct)
    {
        GitCalls++;
        Assert.Contains(Pilot.Remote, args);
        Assert.DoesNotContain(Selected, string.Join(' ', args));
        Assert.DoesNotContain("origin", args);
        Assert.Equal(Run.Worktree, path);
        Assert.Equal("false", settings["GIT_CONFIG_VALUE_2"]);
        if (GitCalls == 1 || args[0] == "push")
        {
            // Check what Git itself resolves, with the wrong credential helper/header present.
            var actual = await Command.Run("git", ["config", "--get-urlmatch", "http.extraHeader", Pilot.Remote], path, ct, 10, settings);
            Assert.Equal("Authorization: Bearer " + Selected, actual.Require("Header missing."));
            var helper = await Command.Run("git", ["config", "--get", "credential.helper"], path, ct, 10, settings);
            Assert.Equal("", helper.Require("Credential helper did not reset."));
        }
        if (args[0] == "ls-remote")
        {
            return new(0, ListedRefs ?? (Remote is null ? "" : Remote + "\t" + Source));
        }

        Assert.Equal(["push", "--porcelain", "--no-follow-tags", "--recurse-submodules=no", Pilot.Remote, $"{Run.Head}:{Source}"], args);
        Pushes++;
        if (Problem == "git-denied")
        {
            return new(1, "denied");
        }

        Remote = Run.Head;
        return new(0, "");
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Queries++;
        Assert.Equal("Bearer " + Selected, request.Headers.Authorization?.ToString());
        var uri = request.RequestUri!;
        Assert.Equal("dev.azure.com", uri.Host);
        Assert.DoesNotContain(Selected, uri.OriginalString);
        var path = uri.AbsolutePath;
        object Rows(params object[] values) => new { count = values.Length, value = values };
        object Pr() => new
        {
            repository = new { name = "reader", id = repo },
            createdBy = new { id = Problem == "pr-owner" ? Guid.Empty : owner },
            reviewers = new[] { new { id = reviewer, vote = 10 } },
            isDraft = false,
            mergeStatus = "succeeded",
            pullRequestId = 81,
            sourceRefName = Source,
            targetRefName = "refs/heads/main",
            title = "Filter",
            status = PrStatus,
            lastMergeCommit = Problem == "unconfirmed merge" ? null : new { commitId = new string('d', 40) },
            lastMergeSourceCommit = new { commitId = Remote },
            description = Description
        };
        object result;
        if (request.Method == HttpMethod.Post)
        {
            Creates++;
            Assert.Equal($"/example/proof/_apis/git/repositories/{repo}/pullrequests", path);
            Assert.Null(Description);
            Assert.Equal(Run.Head, Remote);
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(Source, body.GetProperty("sourceRefName").GetString());
            Assert.Equal("refs/heads/main", body.GetProperty("targetRefName").GetString());
            Assert.Equal("11", body.GetProperty("workItemRefs")[0].GetProperty("id").GetString());
            Assert.DoesNotContain(Selected, body.GetRawText());
            if (Problem == "pr-denied")
            {
                return new(HttpStatusCode.Forbidden);
            }

            Description = body.GetProperty("description").GetString();
            result = Pr();
        }
        else if (request.Method == HttpMethod.Patch)
        {
            Updates++;
            Assert.Equal($"/example/proof/_apis/git/repositories/{repo}/pullrequests/81", path);
            Description = (await request.Content!.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("description").GetString();
            result = Pr();
        }
        else
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            if (Problem == "lost-receipt" && Description is not null && path.EndsWith("/pullrequests", StringComparison.Ordinal))
            {
                return new(HttpStatusCode.Forbidden);
            }

            var user = new { id = Problem == "drift" ? project : owner, isActive = true };
            if (path.Contains("/_apis/permissions/", StringComparison.Ordinal))
            {
                Permissions++;
                Assert.Contains($"repoV2/{project}/{repo}", Uri.UnescapeDataString(uri.Query));
                result = Problem != "permission";
            }
            else
            {
                result = path.Split('/').Last() switch
                {
                    "connectionData" => new
                    {
                        instanceId = instance,
                        authenticatedUser = user,
                        authorizedUser = Problem == "mismatch" ? new { id = repo, isActive = true } : user
                    },
                    "reader" => new
                    {
                        id = Problem == "repo" ? Guid.NewGuid() : repo,
                        name = "reader",
                        webUrl = Pilot.Remote,
                        project = new { id = project, name = "proof" }
                    },
                    "pullrequests" => Description is null ? Rows() : Rows(Pr()),
                    "pushes" => Rows(new
                    {
                        pushedBy = new { id = Problem == "branch-owner" ? project : owner },
                        refUpdates = new[] { new { name = Source, newObjectId = Remote } }
                    }),
                    "81" => Pr(),
                    "iterations" => Rows(new { id = 1, sourceRefCommit = new { commitId = Remote }, createdDate = Host.GetUtcNow().AddMinutes(-1) }),
                    "threads" => Rows(new
                    {
                        publishedDate = Host.GetUtcNow(),
                        properties = new Dictionary<string, Dictionary<string, string>>
                        {
                            ["CodeReviewThreadType"] = new() { ["$value"] = "VoteUpdate" },
                            ["CodeReviewVoteResult"] = new() { ["$value"] = "10" },
                            ["CodeReviewVotedByTfId"] = new() { ["$value"] = reviewer.ToString() }
                        },
                        comments = new[] { new { commentType = "system" } }
                    }),
                    "workitems" => Rows(new { id = "11" }),
                    _ => throw new InvalidOperationException("Unexpected Azure request.")
                };
            }
        }
        if (request.Method == HttpMethod.Get && path.Split('/').Last() is "pullrequests" or "81")
        {
            AfterSnapshot?.Invoke();
        }

        return new(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            http.Dispose();
            Slot.Dispose();
            Host.Dispose();
        }
        base.Dispose(disposing);
    }
}
