using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.WatchReviews;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Infrastructure.Git;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class AzureDeliveryTests
{
    private sealed class Responses(params object[] answers) : HttpMessageHandler, IEntraAccess
    {
        public List<string> Paths { get; } = [];
        public List<JsonElement[]> Patches { get; } = [];
        public Task<string> Get(Guid tenant, CancellationToken ct)
        {
            Assert.Equal(Pilot.Scope.Tenant, tenant);
            return Task.FromResult("fixture");
        }

        public void Forget(Guid tenant) => Assert.Equal(Pilot.Scope.Tenant, tenant);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string path = request.RequestUri!.OriginalString;
            Assert.StartsWith(Pilot.Scope.Url + "/_apis/", path);
            if (request.Method == HttpMethod.Patch)
            {
                Assert.Equal(Pilot.Scope.Url + "/_apis/wit/workitems/11?api-version=7.1", path);
                Assert.Equal("application/json-patch+json", request.Content!.Headers.ContentType!.MediaType);
                Patches.Add((await request.Content.ReadFromJsonAsync<JsonElement[]>(ct))!);
            }
            else
            {
                Assert.Equal(HttpMethod.Get, request.Method);
            }

            var answer = answers[Paths.Count];
            Paths.Add(path);
            if (answer is HttpStatusCode code)
            {
                return new(code);
            }

            return new(HttpStatusCode.OK) { Content = JsonContent.Create(answer) };
        }
    }

    private static object Rows(params object[] value) => new { count = value.Length, value };

    private static object ReportedPr(string status, int number = 63, string name = "reader", string? source = null) =>
        new
        {
            repository = new { name, project = new { name = Pilot.Scope.Project } },
            pullRequestId = number,
            sourceRefName = "refs/heads/story/filter",
            targetRefName = "refs/heads/main",
            title = "Filter",
            status,
            mergeStatus = "succeeded",
            lastMergeSourceCommit = new { commitId = source ?? new string('b', 40) },
            lastMergeCommit = new { commitId = new string('d', 40) }
        };

    private static async Task<Run> WriteReceipt(RunnerFixture f, Run run, string[]? additional = null, bool stale = false)
    {
        var current = f.Runs.Update(run.Id, r => r with
        {
            Stage = Stage.Blocked,
            CompletedDispatch = r.CompletedDispatch ?? Guid.NewGuid(),
            CodexReport = DeliveryReport.Ready,
            Thread = f.Original,
            Message = null
        });
        Directory.CreateDirectory(current.Worktree);
        await File.WriteAllTextAsync(Path.Combine(current.Worktree, "delivery-receipt.json"), JsonSerializer.Serialize(new
        {
            run = current.Id,
            story = current.Story,
            dispatch = stale ? Guid.NewGuid() : current.CompletedDispatch,
            repo = current.Remote,
            result = "ready",
            pr = current.Remote + "/pullrequest/63",
            branch = "story/filter",
            @base = current.Base,
            commit = f.Revision,
            additionalPrs = additional ?? []
        }));
        return current;
    }

    [Theory]
    [InlineData("active")]
    [InlineData("completed")]
    [InlineData("abandoned")]
    [InlineData("unlinked")]
    [InlineData("wrong-head")]
    [InlineData("wrong-repo")]
    [InlineData("denied")]
    [InlineData("stale")]
    public async Task Poll_ShouldReleaseOnlyOnConfirmedMerge_WhenCheckingTheReportedTicket(string state)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var queued = await f.Add();
        var next = queued with { Id = Guid.NewGuid(), Project = "another", Story = 13 };
        await WriteReceipt(f, queued, stale: state == "stale");
        var api = new Responses(state switch
        {
            "denied" => HttpStatusCode.Forbidden,
            "wrong-head" => ReportedPr("completed", source: new string('c', 40)),
            "wrong-repo" => ReportedPr("completed", name: "other"),
            "active" or "abandoned" => ReportedPr(state),
            _ => ReportedPr("completed")
        }, Rows(new { id = state == "unlinked" ? "12" : "11" }));
        using var client = new HttpClient(api);
        var repo = new DeliveryRepository(new Checkout(), api, new AzureQueries(client, api));

        await new WatchReviews(f.Runs, f, repo, f).Poll(default);
        await new WatchReviews(f.Runs, f, repo, f).Poll(default);

        var saved = f.Runs.Get(queued.Id);
        Assert.Equal(state switch
        {
            "completed" => "Merged",
            "active" => "Waiting for merge",
            _ => "Check PR status"
        }, saved.Status);
        Assert.Equal(state == "completed" ? next.Id : null, Application.Delivery.DriveRun.DispatchPolicy.Next([saved, next])?.Id);
        Assert.Equal(state is not ("completed" or "active"), saved.PollError is not null);
        Assert.Equal(0, f.Turns);
        Assert.Empty(api.Patches);
        Assert.Equal(state == "stale", api.Paths.Count == 0);
    }

    [Theory]
    [InlineData("clean")]
    [InlineData("active")]
    [InlineData("dirty")]
    [InlineData("untracked")]
    [InlineData("ignored")]
    [InlineData("ahead")]
    [InlineData("other branch")]
    [InlineData("wrong repo")]
    [InlineData("hidden edit")]
    [InlineData("locked")]
    [InlineData("late file")]
    [InlineData("existing holding folder")]
    [InlineData("cancel after move")]
    public async Task Poll_ShouldOnlyRemoveTheMergedCleanWorktree_WhenGitIsReal(string state)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var root = Directory.CreateDirectory(Path.Join(f.Folder, "team repo")).FullName;
        f.Project = f.Project with { Directories = new() { ["app"] = root } };
        var run = await f.Add();
        var path = Path.Join(run.Worktree, "checkout");
        Directory.CreateDirectory(run.Worktree);
        await CheckoutTests.Git(root, "init", "-b", "main");
        await CheckoutTests.Git(root, "remote", "add", "origin", Pilot.Remote);
        await File.WriteAllTextAsync(Path.Join(root, "book.txt"), "Orbit");
        await File.WriteAllTextAsync(Path.Join(root, ".gitignore"), "local.txt");
        await CheckoutTests.Git(root, "add", "book.txt", ".gitignore");
        await CheckoutTests.Git(root, "commit", "-m", "Seed test project");
        await CheckoutTests.Git(root, "worktree", "add", "-b", "story/filter", path);
        await File.WriteAllTextAsync(Path.Join(path, "book.txt"), "Low Orbit");
        await CheckoutTests.Git(path, "commit", "-am", "Change title");
        f.Revision = await CheckoutTests.Git(path, "rev-parse", "HEAD");
        await WriteReceipt(f, run);

        switch (state)
        {
            case "existing holding folder":
                Directory.CreateDirectory(Path.Join(run.Worktree, "retained-app"));
                break;
            case "hidden edit":
                await CheckoutTests.Git(path, "update-index", "--assume-unchanged", "book.txt");
                goto case "dirty";
            case "dirty":
                await File.AppendAllTextAsync(Path.Join(path, "book.txt"), " unfinished");
                break;
            case "untracked":
            case "ignored":
                await File.WriteAllTextAsync(Path.Join(path, state == "ignored" ? "local.txt" : "new.txt"), "unfinished");
                break;
            case "ahead":
                await CheckoutTests.Git(path, "commit", "--allow-empty", "-m", "Not in the PR");
                break;
            case "other branch":
                await CheckoutTests.Git(path, "switch", "-c", "other");
                break;
            case "wrong repo":
                await CheckoutTests.Git(root, "remote", "set-url", "origin", Pilot.Remote + "-other");
                break;
            case "locked":
                await CheckoutTests.Git(root, "worktree", "lock", path);
                break;
        }

        var api = new Responses(ReportedPr(state == "active" ? "active" : "completed", source: f.Revision), Rows(new { id = "11" }));
        using var client = new HttpClient(api);
        var repo = new DeliveryRepository(new Checkout(), api, new AzureQueries(client, api))
        {
            Git = async (args, folder, _, ct) =>
            {
                if (state == "late file" && args is ["worktree", "move", ..])
                {
                    await File.WriteAllTextAsync(Path.Join(path, "local.txt"), "late edit", ct);
                }
                var reply = await Checkout.Run(folder, ct, args);
                if (state == "cancel after move" && args is ["worktree", "move", ..])
                {
                    throw new OperationCanceledException(ct);
                }
                return reply;
            }
        };
        var watch = new WatchReviews(f.Runs, f, repo, f);
        if (state == "cancel after move")
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => watch.Poll(default));
        }
        else
        {
            await watch.Poll(default);
        }

        var saved = f.Runs.Get(run.Id);
        Assert.Equal(state == "active", saved.HoldsSlot);
        if (state is "cancel after move" or "late file")
        {
            Assert.True(File.Exists(Path.Join(run.Worktree, "retained-app", "book.txt")));
            Assert.Contains(saved.Activity, a => a.Text.Contains("retained-app", StringComparison.Ordinal));
        }
        if (state == "late file")
        {
            var local = Assert.Single(Directory.GetFiles(run.Worktree, "local.txt", SearchOption.AllDirectories));
            Assert.Equal("late edit", await File.ReadAllTextAsync(local));
        }
        else
        {
            Assert.Equal(state is not ("clean" or "cancel after move"), Directory.Exists(path));
        }
        Assert.True(File.Exists(Path.Join(run.Worktree, "delivery-receipt.json")));
        Assert.Equal("Orbit", await File.ReadAllTextAsync(Path.Join(root, "book.txt")));
        Assert.Equal("main", await CheckoutTests.Git(root, "branch", "--show-current"));
        Assert.Equal(f.Original, saved.Thread);
        Assert.Equal(0, f.Turns);
        Assert.Empty(api.Patches);
        if (state is not ("clean" or "active" or "cancel after move"))
        {
            Assert.Contains("Kept", saved.Message);
        }
    }

    [Fact]
    public async Task Drive_ShouldSaveTheReportedPrs_WhenFeedbackIsRequestedBeforeTheFirstPoll()
    {
        using var f = new RunnerFixture { CodexDelivery = true, SkipTest = true };
        var primary = f.Project.Map.Targets.Single();
        var extra = primary with { Name = "api", Remote = Pilot.Scope.Url + "/_git/api" };
        f.Project = f.Project with { Map = f.Project.Map with { Targets = [primary, extra] } };
        var api = new Responses();
        using var client = new HttpClient(api);
        f.DeliveryRepositoryForTests = new DeliveryRepository(new Checkout(), api, new AzureQueries(client, api));
        var queued = await f.Add();
        var url = extra.Remote + "/pullrequest/64";
        f.RunTest = async (run, send) =>
        {
            var current = f.Runs.Get(run.Id);
            Directory.CreateDirectory(current.Worktree);
            await File.WriteAllTextAsync(Path.Combine(current.Worktree, "delivery-receipt.json"), JsonSerializer.Serialize(new
            {
                run = current.Id,
                story = current.Story,
                dispatch = current.Dispatch,
                repo = current.Remote,
                result = "waiting",
                pr = current.Remote + "/pullrequest/63",
                branch = "story/filter",
                @base = current.Base,
                commit = f.Revision,
                additionalPrs = new[] { url }
            }));
            await send(new("Delivery report", "WaitingReview", current.ActiveTurn));
        };

        await f.Driver.Handle(queued.Id, default);
        var resumed = await f.Controls.Resume(f.Project, queued.Id, default);

        Assert.Equal([primary.Remote + "/pullrequest/63", url], resumed.Reported);
        Assert.Empty(api.Paths);
    }

    [Fact]
    public async Task Poll_ShouldKeepEveryRequiredPr_WhenTheFirstLookupFailsBeforeFeedback()
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var primary = f.Project.Map.Targets.Single();
        var extra = primary with { Name = "api", Remote = Pilot.Scope.Url + "/_git/api" };
        f.Project = f.Project with { Map = f.Project.Map with { Targets = [primary, extra] } };
        var queued = await f.Add();
        var url = extra.Remote + "/pullrequest/64";
        await WriteReceipt(f, queued, [url]);
        var links = Rows(new { id = "11" });
        var api = new Responses(HttpStatusCode.Forbidden, ReportedPr("completed"), links, ReportedPr("active", 64, "api"), links);
        using var client = new HttpClient(api);
        var repo = new DeliveryRepository(new Checkout(), api, new AzureQueries(client, api));
        var watcher = new WatchReviews(f.Runs, f, repo, f);

        await watcher.Poll(default);
        var waiting = f.Runs.Get(queued.Id);
        Assert.NotNull(waiting.PollError);
        Assert.Contains(url, waiting.Reported);
        f.Advance();
        f.Runs.Update(waiting.Id, r => r with { CompletedDispatch = Guid.NewGuid() });
        await WriteReceipt(f, queued);
        await watcher.Poll(default);

        Assert.True(f.Runs.Get(queued.Id).HoldsSlot);
        Assert.Equal(5, api.Paths.Count);
        Assert.Empty(api.Patches);
    }

    [Theory]
    [InlineData("active")]
    [InlineData("completed")]
    [InlineData("abandoned")]
    [InlineData("foreign")]
    [InlineData("omitted")]
    public async Task Poll_ShouldRequireEveryReportedMerge_WhenOneStorySpansRepositories(string second)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var primary = f.Project.Map.Targets.Single();
        var extra = primary with { Name = "api", Remote = Pilot.Scope.Url + "/_git/api" };
        f.Project = f.Project with { Map = f.Project.Map with { Targets = [primary, extra] } };
        var queued = await f.Add();
        if (second == "omitted")
        {
            f.Runs.Update(queued.Id, r => r with { Reported = [extra.Remote + "/pullrequest/64"] });
        }
        await WriteReceipt(f, queued, second == "omitted" ? [] : [(second == "foreign" ? "https://example.org" : extra.Remote) + "/pullrequest/64"]);
        var links = Rows(new { id = "11" });
        var api = new Responses(ReportedPr("completed"), links, ReportedPr(second == "omitted" ? "active" : second, 64, "api"), links);
        using var client = new HttpClient(api);
        var repo = new DeliveryRepository(new Checkout(), api, new AzureQueries(client, api));

        await new WatchReviews(f.Runs, f, repo, f).Poll(default);

        var saved = f.Runs.Get(queued.Id);
        Assert.Equal(second != "completed", saved.HoldsSlot);
        Assert.Equal(second == "foreign" ? 0 : 4, api.Paths.Count);
        Assert.Equal(second == "foreign" ? 0 : 2, saved.Reported.Length);
        Assert.Empty(api.Patches);
    }

    [Fact]
    public async Task Read_ShouldIdentifyTheDeniedOperation_WhenTheScopedAccountLacksAccess()
    {
        var responses = new Responses(HttpStatusCode.Forbidden);
        using var client = new HttpClient(responses);
        var api = new AzureQueries(client, responses);
        var url = Pilot.Scope.Url + "/_apis/wit/workitems/11?api-version=7.1";

        var error = await Assert.ThrowsAsync<FlowException>(() => api.Get(Pilot.Scope, url, default));

        Assert.True(error.Denied);
        Assert.Contains("GET wit/workitems/11", error.Message);
        Assert.Contains("403", error.Message);
        Assert.DoesNotContain("sign in", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([url], responses.Paths);
    }

    [Theory]
    [InlineData("ok", true, CheckState.Passed)]
    [InlineData("current-heading", true, CheckState.Passed)]
    [InlineData("current-markdown", true, CheckState.Passed)]
    [InlineData("current-label", true, CheckState.Passed)]
    [InlineData("current-ambiguous", false, CheckState.Passed)]
    [InlineData("current-secret", false, CheckState.Passed)]
    [InlineData("current-unrelated", false, CheckState.Passed)]
    [InlineData("legacy-demo-only", false, CheckState.Passed)]
    [InlineData("vote-on-previous-push", false, CheckState.Passed)]
    [InlineData("required-missing", false, CheckState.Passed)]
    [InlineData("author-only", false, CheckState.Passed)]
    [InlineData("unlinked", false, CheckState.Passed)]
    [InlineData("demo-for-prior-head", false, CheckState.Passed)]
    [InlineData("secret-link", false, CheckState.Passed)]
    [InlineData("foreign-repo", false, CheckState.Stale)]
    [InlineData("previous-merge", false, CheckState.Stale)]
    [InlineData("queued-before-push", false, CheckState.Stale)]
    [InlineData("missing", false, CheckState.Missing)]
    [InlineData("pending", false, CheckState.Pending)]
    [InlineData("failed", false, CheckState.Failed)]
    [InlineData("canceled", false, CheckState.Blocked)]
    [InlineData("denied", false, CheckState.Missing)]
    [InlineData("other-iteration", false, CheckState.Stale)]
    [InlineData("thread-resolved", true, CheckState.Passed)]
    [InlineData("thread-missing", false, CheckState.Passed)]
    [InlineData("thread-unknown", false, CheckState.Passed)]
    [InlineData("thread-empty", false, CheckState.Passed)]
    [InlineData("thread-comments", false, CheckState.Passed)]
    [InlineData("thread-type", false, CheckState.Passed)]
    [InlineData("thread-body", false, CheckState.Passed)]
    [InlineData("feedback", false, CheckState.Passed)]
    [InlineData("unresolved-prior", false, CheckState.Passed)]
    [InlineData("unknown-author", false, CheckState.Passed)]
    public async Task Review_ShouldUseOnlyCurrentLinkedEvidence_WhenReadingAzure(string scenario, bool done, CheckState state)
    {
        using var f = new RunnerFixture();
        var queued = await f.Add();
        await f.Deliver(queued.Id);
        var run = f.Runs.Get(queued.Id);
        var now = f.GetUtcNow();
        var earlier = now.AddMinutes(-1);
        var author = Guid.NewGuid();
        var reviewer = scenario == "author-only" ? author : Guid.NewGuid();
        var repoId = Guid.NewGuid();
        var merge = new string('d', 40);
        var evidence = scenario == "demo-for-prior-head" ? merge : f.Revision;
        var url = scenario == "secret-link" ? "https://example.net/demo?sig=secret" : "https://example.net/demo";
        var pr = new
        {
            pullRequestId = 123,
            repository = new { id = repoId, name = "reader" },
            sourceRefName = "refs/heads/" + run.Branch,
            targetRefName = "refs/heads/main",
            lastMergeSourceCommit = new { commitId = f.Revision },
            lastMergeCommit = new { commitId = merge },
            createdBy = new { id = author },
            reviewers = new object[] { new { id = reviewer, vote = 10 }, new { id = Guid.NewGuid(), isRequired = scenario == "required-missing", vote = 0 } },
            status = "active",
            isDraft = false,
            mergeStatus = "succeeded",
            title = "Demo",
            description = scenario switch
            {
                "current-heading" => $"## Demo\n\n[Search results]({url})\n\n## Notes\nOther material",
                "current-markdown" or "legacy-demo-only" => $"[Demo]({url})",
                "current-label" => $"Demo: {url}",
                "current-ambiguous" => $"## Demo\n{url}\nhttps://example.net/other",
                "current-secret" => $"## Demo\n{url}?sig=secret",
                "current-unrelated" => $"## What changed\n{url}",
                _ => $"Example\nEvidence {evidence} {url}"
            }
        };
        static object Property(string value) => new Dictionary<string, string> { ["$value"] = value };
        var vote = new
        {
            id = 3,
            publishedDate = scenario == "vote-on-previous-push" ? earlier : now,
            properties = new Dictionary<string, object>
            {
                ["CodeReviewThreadType"] = Property("VoteUpdate"),
                ["CodeReviewVoteResult"] = Property("10"),
                ["CodeReviewVotedByTfId"] = Property(reviewer.ToString())
            },
            comments = new[] { new { commentType = "system" } }
        };
        object Thread(int id, Guid user, string content, string status = "active", int at = 2) => new
        {
            id,
            status,
            pullRequestThreadContext = new { iterationContext = new { secondComparingIteration = at } },
            comments = new[] { new { id = 1, commentType = "text", content, author = new { id = user }, lastContentUpdatedDate = now } }
        };
        object extra = scenario switch
        {
            "thread-missing" => new { id = 10, comments = new[] { new { id = 1, commentType = "text", content = "Needs a fix", author = new { id = reviewer }, publishedDate = now } } },
            "thread-unknown" => Thread(10, reviewer, "Needs a fix", "unexpected"),
            "thread-empty" => new { id = 10, comments = Array.Empty<object>() },
            "thread-comments" => new { id = 10, status = "active" },
            "thread-type" => new { id = 10, status = "active", comments = new[] { new { id = 1, content = "Needs a fix" } } },
            "thread-body" => Thread(10, reviewer, " "),
            _ => Thread(10, reviewer, "Already answered", "byDesign")
        };
        var threads = Rows(vote, extra, new { id = 11, isDeleted = true },
            new { id = 12, comments = new[] { new { isDeleted = true } } }, Thread(13, reviewer, "Resolved", "wontFix"),
            Thread(4, author, "My own message"), Thread(5, reviewer, "Thanks!"),
            Thread(6, reviewer, "Already resolved", "fixed"), Thread(7, reviewer, "Old iteration", scenario == "unresolved-prior" ? "active" : "fixed", at: 1),
            Thread(9, scenario == "unknown-author" ? Guid.Empty : author, "Please check again"),
            Thread(8, reviewer, "Check long book titles", scenario == "feedback" ? "active" : "closed"));
        var iterations = Rows(new { id = 1, sourceRefCommit = new { commitId = merge }, createdDate = earlier },
            new { id = 2, sourceRefCommit = new { commitId = scenario == "other-iteration" ? merge : f.Revision }, createdDate = now });
        var build = new
        {
            id = 95,
            definition = new { id = 42 },
            repository = new { id = scenario == "foreign-repo" ? Guid.NewGuid() : repoId },
            reason = "pullRequest",
            sourceBranch = "refs/pull/123/merge",
            sourceVersion = scenario == "previous-merge" ? f.Revision : merge,
            queueTime = scenario == "queued-before-push" ? earlier : now,
            status = scenario == "pending" ? "inProgress" : "completed",
            result = scenario is "failed" or "canceled" ? scenario : "succeeded"
        };
        object builds = scenario switch { "missing" => Rows(), "denied" => HttpStatusCode.Forbidden, _ => Rows(build) };
        using var transport = new Responses(pr, threads, Rows(new { id = scenario == "unlinked" ? "14" : "11" }), iterations, builds,
            new { records = new[] { new { type = "Task", state = "completed", result = "failed", attempt = 3 } } });
        using var client = new HttpClient(transport, false);
        var repo = new DeliveryRepository(new Checkout(), transport, new AzureQueries(client, transport));
        if (scenario.StartsWith("thread-", StringComparison.Ordinal))
        {
            // Only the first read varies. A clean second read cannot rescue an incomplete first one.
            f.Page = f.Current(demo: url);
            f.Advance();
            await new WatchReviews(f.Runs, f, repo, f, f.Board).Poll(default);
            var observed = f.Runs.Get(queued.Id);
            Assert.Equal(Stage.Watching, observed.Stage);
            Assert.Equal(done, observed.VerifiedHandoff);
            Assert.Equal(done ? 1 : 0, f.Writes.Moves);
            Assert.Equal(done ? "Validate" : "Build", f.Pilot.Story.Column);
            Assert.Equal(2, f.Turns);
            Assert.Empty(f.Writes.Comments);
            Assert.Empty(transport.Patches);
            if (!done)
            {
                Assert.NotNull(observed.PollError);
                Assert.Null(observed.Checks);
                Assert.Null(observed.Intent);
            }
            return;
        }
        if (scenario is "denied" or "other-iteration" or "unknown-author")
        {
            var ex = await Assert.ThrowsAsync<FlowException>(() => repo.Review(Pilot.Work, ReviewTarget.From(run), default));
            Assert.Equal(scenario == "denied", ex.Denied);
            Assert.Empty(transport.Patches);
            return;
        }
        var target = ReviewTarget.From(run) with { CurrentDemo = scenario.StartsWith("current-", StringComparison.Ordinal) };
        var page = await repo.Review(Pilot.Work, target, default);
        var checks = Assert.IsType<PrChecks>(page.Checks);
        Assert.Equal(done, checks.Complete(run.Policy!.Plan));
        Assert.Equal(state, Assert.Single(checks.Builds).State);
        if (scenario == "failed")
        {
            Assert.Equal(3, checks.Builds[0].Attempt);
        }

        if (scenario == "feedback")
        {
            Assert.Equal("Check long book titles", Assert.Single(page.Comments).Body);
        }
        else
        {
            Assert.Empty(page.Comments);
        }

        Assert.Contains("definitions=42&branchName=refs%2Fpull%2F123%2Fmerge", transport.Paths[4]);
        Assert.Empty(transport.Patches);
    }

    [Theory]
    [InlineData("New", 4)]
    [InlineData("Active", 3)]
    public async Task ToBuild_ShouldUseTheExactTeamMapping_WhenTheTicketNeedsAColumnChange(string state, int count)
    {
        const string field = "WEF_AAAAAAAA11111111BBBBBBBB22222222_Kanban.Column";
        using var replies = new Responses(new { });
        using var client = new HttpClient(replies, false);
        var updates = new StoryUpdates(new AzureQueries(client, replies));
        var story = new Pilot().Story with { Column = "Refinement", State = state };
        var position = new Position(Pilot.Board with { Field = field }, story, DateTimeOffset.UtcNow);

        await updates.ToBuild(Pilot.Scope, position, default);

        var move = Assert.Single(replies.Patches);
        Assert.Equal(count, move.Length);
        Assert.Equal(("test", "/rev", 1), (move[0].GetProperty("op").GetString(), move[0].GetProperty("path").GetString(), move[0].GetProperty("value").GetInt32()));
        Assert.Equal(("test", "/fields/" + field, "Refinement"), Operation(move[1]));
        if (state == "New")
        {
            Assert.Equal(("add", "/fields/System.State", "Active"), Operation(move[2]));
        }
        Assert.Equal(("add", "/fields/" + field, "Build"), Operation(move[^1]));
        await Assert.ThrowsAsync<FlowException>(() => updates.ToBuild(Pilot.Scope,
            position with { Board = Pilot.Board with { Field = "System.BoardColumn" } }, default));
        Assert.Single(replies.Patches);

        static (string?, string?, string?) Operation(JsonElement patch) => (patch.GetProperty("op").GetString(),
            patch.GetProperty("path").GetString(), patch.GetProperty("value").GetString());
    }

    [Fact]
    public async Task StoryUpdates_ShouldUseOnlyRevisionGuardedPatches_WhenAdvancingOrReporting()
    {
        const string field = "WEF_AAAAAAAA11111111BBBBBBBB22222222_Kanban.Column";
        const string marker = "[studio-flow:id:permission]";
        var history = Rows(new
        {
            workItemId = 11,
            fields = new Dictionary<string, object> { ["System.History"] = new { newValue = "test " + marker } }
        });
        using var replies = new Responses(new { }, new { }, history, HttpStatusCode.PreconditionFailed);
        using var client = new HttpClient(replies, false);
        var updates = new StoryUpdates(new AzureQueries(client, replies));
        var position = new Position(Pilot.Board with { Field = field }, new Pilot().Story, DateTimeOffset.UtcNow);
        await updates.ToValidate(Pilot.Scope, position, default);
        await updates.Comment(Pilot.Scope, 11, 2, marker, "Fix <required> access.", "https://example.org/test", default);
        Assert.True(await updates.HasComment(Pilot.Scope, 11, marker, default));
        Assert.Equal(2, replies.Patches.Count);
        var move = replies.Patches[0];
        Assert.Equal(3, move.Length);
        Assert.Equal("/rev", move[0].GetProperty("path").GetString());
        Assert.Equal("test", move[0].GetProperty("op").GetString());
        Assert.Equal(1, move[0].GetProperty("value").GetInt32());
        Assert.Equal("test", move[1].GetProperty("op").GetString());
        Assert.Equal("Build", move[1].GetProperty("value").GetString());
        Assert.Equal("/fields/" + field, move[1].GetProperty("path").GetString());
        Assert.Equal("/fields/" + field, move[2].GetProperty("path").GetString());
        Assert.Equal("Validate", move[2].GetProperty("value").GetString());
        var comment = replies.Patches[1];
        Assert.Equal(2, comment.Length);
        Assert.Equal("/rev", comment[0].GetProperty("path").GetString());
        Assert.Equal(2, comment[0].GetProperty("value").GetInt32());
        Assert.Equal("/fields/System.History", comment[1].GetProperty("path").GetString());
        Assert.Contains("&lt;required&gt;", comment[1].GetProperty("value").GetString());
        await Assert.ThrowsAsync<FlowException>(() => updates.ToValidate(Pilot.Scope, position with
        {
            Story = position.Story with { Column = "Sign Off" }
        }, default));
        var denied = await Assert.ThrowsAsync<FlowException>(() => updates.ToValidate(Pilot.Scope, position, default));
        Assert.True(denied.Denied);
        Assert.Equal(4, replies.Paths.Count);
    }
}
