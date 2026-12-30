using System.Net;
using System.Net.Http.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.WatchReviews;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Infrastructure.Git;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class PublicationLookupTests
{
    private const string Pulls = "https://dev.azure.com/example/proof/_apis/git/repositories/reader/pullrequests";

    // Keep the real Azure query and Git delivery adapters. Replace only the
    // transport and sign-in, so no fixture can send a network request.
    private sealed class Replies(params object[] answers) : HttpMessageHandler, IEntraAccess
    {
        public List<string> Gets { get; } = [];
        public Task<string> Get(Guid tenant, CancellationToken ct)
        {
            Assert.Equal(Pilot.Scope.Tenant, tenant);
            return Task.FromResult("fixture");
        }
        public void Forget(Guid tenant) => throw new InvalidOperationException();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.InRange(Gets.Count, 0, answers.Length - 1);
            var result = answers[Gets.Count];
            Gets.Add(request.RequestUri!.OriginalString);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) });
        }
    }

    private static object Pr(Run run, string head, string? anomaly = null) => new
    {
        pullRequestId = anomaly switch { "id" => 0, "different-number" => 124, _ => 123 },
        repository = new { name = anomaly == "repo" ? "other" : "reader" },
        sourceRefName = anomaly == "source" ? "refs/heads/another" : "refs/heads/" + run.Branch,
        targetRefName = anomaly == "target" ? "refs/heads/other" : "refs/heads/main",
        status = anomaly == "status" ? "unknown" : "active",
        title = "Read the list",
        lastMergeSourceCommit = new { commitId = anomaly == "revision" ? new string('c', 40) : head }
    };

    private static async Task<(int? Number, bool Linked)> Find(Run run, string head, Replies replies)
    {
        using var client = new HttpClient(replies);
        var repo = new DeliveryRepository(new Checkout(), replies, new AzureQueries(client, replies));
        var result = await repo.FindPublication(Pilot.Work, run, head, default);
        return (result.Pr?.Number, result.Linked);
    }

    [Theory]
    [InlineData("11", true)]
    [InlineData("12", false)]
    public async Task PublicationLookup_ShouldVerifyBranchAndLink_WhenTheLocalPrIdIsMissing(string linked, bool matches)
    {
        using var f = new RunnerFixture();
        var run = await f.Add();
        Assert.Null(run.Pr);
        var replies = new Replies(new { count = 1, value = new[] { Pr(run, f.Revision) } },
            new { count = 1, value = new[] { new { id = linked } } });
        var result = await Find(run, f.Revision, replies);
        Assert.Equal(123, result.Number);
        Assert.Equal(matches, result.Linked);
        var source = Uri.EscapeDataString("refs/heads/" + run.Branch);
        Assert.Equal([
            $"{Pulls}?searchCriteria.sourceRefName={source}&searchCriteria.status=all&api-version=7.1",
            $"{Pulls}/123/workitems?api-version=7.1"
        ], replies.Gets);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("different-number")]
    [InlineData("incomplete-threads")]
    public async Task Review_ShouldHoldTheOriginalPr_WhenAReadIsUncertain(string anomaly)
    {
        using var f = new RunnerFixture();
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        var original = f.Runs.Get(run.Id);
        var empty = new { count = 0, value = Array.Empty<object>() };
        var valid = Pr(run, f.Revision);
        using var replies = anomaly == "incomplete-threads"
            ? new Replies(valid, new { count = 1, value = Array.Empty<object>() }, valid, empty)
            : new Replies(Pr(run, f.Revision, anomaly), valid, empty);
        using var client = new HttpClient(replies, disposeHandler: false);
        var repo = new DeliveryRepository(new Checkout(), replies, new AzureQueries(client, replies));
        var watch = new WatchReviews(f.Runs, f, repo, f);
        f.Advance();
        await watch.Poll(default);
        var stale = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Watching, stale.Stage);
        Assert.Equal(original.Pr, stale.Pr);
        Assert.NotNull(stale.PollError);
        Assert.Null(stale.LastPoll);
        Assert.Empty(stale.Pending);
        Assert.Equal(f.GetUtcNow().AddMinutes(5), stale.NextPoll);
        var requests = replies.Gets.Count;
        Assert.Equal(anomaly == "incomplete-threads" ? 2 : 1, requests);
        f.Advance(4);
        await watch.Poll(default);
        Assert.Equal(requests, replies.Gets.Count);
        f.Advance(1);
        await watch.Poll(default);
        var current = f.Runs.Get(run.Id);
        Assert.Null(current.PollError);
        Assert.Equal(f.GetUtcNow(), current.LastPoll);
        Assert.Equal(Stage.Watching, current.Stage);
        Assert.Equal(original.Pr, current.Pr);
        Assert.Equal(original.Thread, current.Thread);
        Assert.Equal(1, f.Turns);
        Assert.Equal(requests + 2, replies.Gets.Count);
        Assert.Equal($"{Pulls}/123?api-version=7.1", replies.Gets[^2]);
        Assert.Equal($"{Pulls}/123/threads?api-version=7.1", replies.Gets[^1]);
    }

    [Fact]
    public async Task PublicationLookup_ShouldReportNoPr_WhenTheResponseIsVerifiablyEmpty()
    {
        using var f = new RunnerFixture();
        var replies = new Replies(new { count = 0, value = Array.Empty<object>() });
        var result = await Find(await f.Add(), f.Revision, replies);
        Assert.Null(result.Number);
        Assert.False(result.Linked);
        Assert.Single(replies.Gets);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("target")]
    [InlineData("repo")]
    [InlineData("id")]
    [InlineData("status")]
    [InlineData("revision")]
    [InlineData("duplicate")]
    [InlineData("truncated")]
    public async Task PublicationLookup_ShouldRejectAmbiguousRows_WhenReconcilingWork(string anomaly)
    {
        using var f = new RunnerFixture();
        var run = await f.Add();
        var item = Pr(run, f.Revision, anomaly);
        object[] rows = anomaly switch { "truncated" => [], "duplicate" => [item, item], _ => [item] };
        var replies = new Replies(new { count = anomaly == "truncated" ? 1 : rows.Length, value = rows },
            new { count = 1, value = new[] { new { id = "11" } } });
        await Assert.ThrowsAsync<FlowException>(() => Find(run, f.Revision, replies));
        Assert.Single(replies.Gets);
    }
}
