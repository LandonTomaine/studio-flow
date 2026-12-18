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
