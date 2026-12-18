using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Delivery.PublishDemo;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Processes;
using StudioFlow.Infrastructure.Storage;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class DemoPublishingTests
{
    private sealed class Azure(RunnerFixture fixture) : HttpMessageHandler, IEntraAccess
    {
        private readonly Guid project = Guid.NewGuid();
        public readonly Guid Attachment = Guid.NewGuid();
        public readonly byte[] Proof = "Story 11\r\nVerified examples.\r\n"u8.ToArray();
        public string Url => $"https://dev.azure.com/example/{project}/_apis/wit/attachments/{Attachment}";
        public string Issue = "";
        public int Uploads, Links, Downloads;
        public Task<string> Get(Guid tenant, CancellationToken ct)
        {
            Assert.Equal(Pilot.Scope.Tenant, tenant);
            return Task.FromResult("fixture");
        }

        public void Forget(Guid tenant) => Assert.Equal(Pilot.Scope.Tenant, tenant);

        public async Task<string> Publish(string name = "demo notes.txt")
        {
            var files = new LocalFiles(fixture.Folder);
            await File.WriteAllBytesAsync(Path.Join(fixture.Folder, name), Proof);
            using var client = new HttpClient(this, disposeHandler: false);
            var tool = new PublishDemo(new(fixture.Pilot, fixture, fixture, fixture.Pilot), new DemoAttachments(new(client, this), files));
            return await tool.Handle(fixture.Project, fixture.Pilot.Story.Parent, 11, fixture.Folder, name, default);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("fixture", request.Headers.Authorization?.Parameter);
            var url = request.RequestUri!.AbsoluteUri;
            if (url == "https://dev.azure.com/example/_apis/projects/proof?api-version=7.1")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = project, name = "proof" }) };
            }
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal($"https://dev.azure.com/example/{project}/_apis/wit/attachments?fileName=demo%20notes.txt&api-version=7.1", url);
                Assert.Equal("application/octet-stream", request.Content!.Headers.ContentType!.MediaType);
                Assert.Equal(Proof, await request.Content.ReadAsByteArrayAsync(ct));
                Uploads++;
                if (Issue == "lost")
                {
                    throw new HttpRequestException();
                }

                if (Issue == "denied")
                {
                    return new(HttpStatusCode.Forbidden);
                }

                if (Issue == "duplicate-id")
                {
                    return new(HttpStatusCode.Created)
                    {
                        Content = new StringContent($$"""{"id":"{{Guid.NewGuid()}}","id":"{{Attachment}}"}""")
                    };
                }

                return new(HttpStatusCode.Created)
                {
                    Content = JsonContent.Create(new
                    {
                        id = Issue == "no-id" ? Guid.Empty : Attachment,
                        url = Url + "?fileName=demo%20notes.txt"
                    })
                };
            }
            if (request.Method == HttpMethod.Patch)
            {
                Assert.Equal(Pilot.Scope.Url + "/_apis/wit/workitems/11?api-version=7.1", url);
                Assert.Equal("application/json-patch+json", request.Content!.Headers.ContentType!.MediaType);
                var ops = (await request.Content.ReadFromJsonAsync<JsonElement[]>(ct))!;
                var ticket = fixture.Pilot.Story;
                Assert.Equal(2, ops.Length);
                Assert.Equal(("test", "/rev", ticket.Rev), (ops[0].GetProperty("op").GetString(),
                    ops[0].GetProperty("path").GetString(), ops[0].GetProperty("value").GetInt32()));
                var value = ops[1].GetProperty("value");
                Assert.Equal(("add", "/relations/-", "AttachedFile", Url), (ops[1].GetProperty("op").GetString(),
                    ops[1].GetProperty("path").GetString(), value.GetProperty("rel").GetString(), value.GetProperty("url").GetString()));
                Assert.Contains(Attachment.ToString(), File.ReadAllText(Directory.GetFiles(Path.Join(fixture.Folder, "demos"), "*.json").Single()));
                Links++;
                if (Issue == "stale")
                {
                    return new(HttpStatusCode.Conflict);
                }

                if (Issue != "missing")
                {
                    fixture.Pilot.Story = ticket with
                    {
                        Rev = ticket.Rev + 1,
                        Attachments = [new("demo notes.txt", Url + "?fileName=demo%20notes.txt")]
                    };
                }

                if (Issue == "interrupted")
                {
                    throw new HttpRequestException();
                }

                return new(HttpStatusCode.OK);
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(Url + "?fileName=demo%20notes.txt&api-version=7.1", url);
            Downloads++;
            var corrupt = Issue == "changed" && fixture.Pilot.Story.Attachments.Length != 0;
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(corrupt ? "different"u8.ToArray() : Proof) };
        }
    }

    [Theory]
    [InlineData("stale", 2)]
    [InlineData("interrupted", 1)]
    [InlineData("changed", 1)]
    [InlineData("missing", 2)]
    public async Task Demo_ShouldVerifyTheLinkedBytesAndReuseTheUpload_WhenARequestNeedsRecovery(string issue, int patches)
    {
        using var f = new RunnerFixture();
        f.Pilot.Story = f.Pilot.Story with { Parent = null };
        using var azure = new Azure(f) { Issue = issue };
        var error = await Assert.ThrowsAsync<FlowException>(() => azure.Publish());
        Assert.Contains(issue == "changed" ? "download" : "link", error.Message);
        azure.Issue = "";

        var link = await azure.Publish("renamed.txt");

        Assert.Equal(azure.Url + "?fileName=demo%20notes.txt&api-version=7.1", link);
        Assert.Equal((1, patches, "Build"), (azure.Uploads, azure.Links, f.Pilot.Story.Column));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Demo_ShouldVerifyWithoutPosting_WhenTheTicketAlreadyHasThisProof(bool foreign)
    {
        using var f = new RunnerFixture();
        using var azure = new Azure(f);
        var url = foreign ? azure.Url.Replace("dev.azure.com", "example.invalid") : azure.Url;
        f.Pilot.Story = f.Pilot.Story with { Attachments = [new("demo notes.txt", url)] };

        if (foreign)
        {
            await Assert.ThrowsAsync<FlowException>(() => azure.Publish());
        }
        else
        {
            Assert.StartsWith(azure.Url, await azure.Publish());
        }

        Assert.Equal((0, 0, foreign ? 0 : 1), (azure.Uploads, azure.Links, azure.Downloads));
    }

    [Fact]
    public async Task Demo_ShouldRefuseToWrite_WhenTheTicketBelongsToAnotherProject()
    {
        using var f = new RunnerFixture();
        using var azure = new Azure(f);
        f.Pilot.Story = f.Pilot.Story with { Tags = "studio:another" };

        var error = await Assert.ThrowsAsync<FlowException>(() => azure.Publish());

        Assert.Contains("different project", error.Message);
        Assert.Equal((0, 0, 0), (azure.Uploads, azure.Links, azure.Downloads));
    }

    [Theory]
    [InlineData("lost")]
    [InlineData("no-id")]
    [InlineData("duplicate-id")]
    public async Task Demo_ShouldAvoidDuplicatePosts_WhenTheUploadOutcomeIsUnknown(string issue)
    {
        using var f = new RunnerFixture();
        using var azure = new Azure(f) { Issue = issue };

        foreach (var name in new[] { "demo notes.txt", "renamed.txt" })
        {
            var error = await Assert.ThrowsAsync<FlowException>(() => azure.Publish(name));
            Assert.Contains("Do not upload again", error.Message);
            Assert.DoesNotContain("and retry", error.Message);
        }
        Assert.Equal((1, 0, 0), (azure.Uploads, azure.Links, azure.Downloads));
    }

    [Fact]
    public async Task Demo_ShouldReturnOnlyTheVerifiedDownload_WhenPublishingFromAnApprovedFeature()
    {
        using var f = new RunnerFixture();
        using var azure = new Azure(f);

        var link = await azure.Publish();
        Assert.Equal(azure.Url + "?fileName=demo%20notes.txt&api-version=7.1", link);
        Assert.Equal(link, await azure.Publish());

        Assert.Equal((1, 1, 3), (azure.Uploads, azure.Links, azure.Downloads));
        Assert.Empty(f.Runs.List());
        Assert.Equal("Build", f.Pilot.Story.Column);
    }

    [Fact]
    public async Task Demo_ShouldLeaveLocalWorkAndNativeControlsAlone_WhenTheAttachmentIsDenied()
    {
        using var f = new RunnerFixture { CodexDelivery = true, SkipTest = true };
        using var azure = new Azure(f) { Issue = "denied" };
        var queued = await f.Add();
        f.RunTest = async (run, send) =>
        {
            var error = await Assert.ThrowsAsync<FlowException>(() => azure.Publish());
            Assert.True(error.Denied);
            Assert.Contains("403", error.Message);
            await File.WriteAllTextAsync(Path.Join(f.Folder, "local.test.cjs"),
                "require('node:test')('local check', () => require('node:assert').equal(2 + 2, 4))");
            var test = await Command.Run("node", ["--test", "local.test.cjs"], f.Folder, default);
            Assert.Equal(0, test.Code);
            Assert.Contains("pass 1", test.Output);
            await send(new("Delivery report", "WaitingReview", f.Runs.Get(run.Id).ActiveTurn));
        };

        await f.Driver.Handle(queued.Id, default);

        var result = f.Runs.Get(queued.Id);
        Assert.Equal((1, 0, 1, "Waiting for PR review"), (azure.Uploads, azure.Links, f.Turns, result.Status));
        Assert.False(result.VerifiedHandoff || DispatchPolicy.HasPublicationGrant(result));
        var turn = CodexModels.Turn(result, f.LastAssignment);
        Assert.Equal(["input", "summary", "threadId"], turn.Keys.Order());
        var prompt = JsonSerializer.SerializeToElement(turn["input"])[0].GetProperty("text").GetString()!;
        var available = BootstrapChat.FindCheckout() is string root && File.Exists(BootstrapChat.Helper(root));
        Assert.Contains(available ? "publish-demo 'pilot' 10 11 'demo.html'" : "Use the team's direct path", prompt);
    }
}
