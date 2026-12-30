using System.Net;
using System.Net.Http.Json;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Boards;

public sealed class CaseAccessTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Read_ShouldKeepTheBoardUsable_WhenTestPlansIsUnavailable(bool linked, bool denied)
    {
        var api = new BoardResponses(linked, denied);
        using var client = new HttpClient(api);
        var board = new TeamBoard(new(client, api), TimeProvider.System);

        var view = await board.Read(Pilot.Scope, default);
        var live = await board.Position(Pilot.Scope, 11, default);

        Assert.Equal(11, Assert.Single(view.Tickets).Id);
        Assert.Equal(linked ? new[] { 15 } : [], live.Story.Tests);
        Assert.Equal(linked && denied, view.CaseWarning is not null);
        Assert.Equal(linked ? 1 : 0, api.PlanReads);
    }

    [Theory]
    [InlineData("Validate", false)]
    [InlineData("Review", true)]
    public async Task Read_ShouldRequireBuildAndValidateWithoutSignOff_WhenShowingMappingAdvice(string second, bool warning)
    {
        var api = new BoardResponses(false, false) { SecondColumn = second };
        using var client = new HttpClient(api);
        var board = new TeamBoard(new(client, api), TimeProvider.System);

        var view = await board.Read(Pilot.Scope, default);

        Assert.Equal(warning, view.Definition.Note is not null);
        if (warning)
        {
            Assert.Contains("Build", view.Definition.Note);
            Assert.Contains("Validate", view.Definition.Note);
            Assert.DoesNotContain("Sign-off", view.Definition.Note);
        }
    }

    [Theory]
    [InlineData("linked")]
    [InlineData("different project")]
    [InlineData("wrong response")]
    public async Task Read_ShouldLimitPrReadsToTheSelectedProject_WhenAStoryHasArtifactLinks(string situation)
    {
        var api = new BoardResponses(false, false) { Pull = situation };
        using var client = new HttpClient(api);
        var board = new TeamBoard(new(client, api), TimeProvider.System);
        if (situation == "wrong response")
        {
            await Assert.ThrowsAsync<FlowException>(() => board.Read(Pilot.Scope, default));
            return;
        }

        var snapshot = await board.Read(Pilot.Scope, default);

        Assert.Equal(situation == "linked" ? 1 : 0, api.PullReads);
        var story = Assert.Single(snapshot.Tickets);
        Assert.Equal(situation == "linked" ? 1 : 0, story.PullRequests.Length);
        Assert.Equal(["https://example.invalid/demo"], story.Hyperlinks);
    }

    [Theory]
    [InlineData("other/_apis/wit/attachments/")]
    [InlineData("proof/_apis/other/_apis/wit/attachments/")]
    public async Task AttachmentHash_ShouldRejectTheLink_WhenTheAttachmentIsOutsideScope(string path)
    {
        var api = new BoardResponses(false, false);
        using var client = new HttpClient(api);
        var board = new TeamBoard(new(client, api), TimeProvider.System);

        await Assert.ThrowsAsync<FlowException>(() => board.AttachmentHash(Pilot.Scope,
            new("demo.html", $"https://dev.azure.com/example/{path}{Guid.NewGuid()}"), default));

        Assert.Equal(0, api.Downloads);
    }

    [Theory]
    [InlineData("org")]
    [InlineData("name")]
    [InlineData("id")]
    public async Task Attachment_ShouldDownloadByIdFromTheRegisteredProject_WhenTheLinkIsInScope(string style)
    {
        var api = new BoardResponses(false, false);
        using var client = new HttpClient(api);
        var queries = new AzureQueries(client, api);
        var root = "https://dev.azure.com/example";
        var path = style switch { "org" => root, "name" => Pilot.Scope.Url, _ => $"{root}/{api.Project}" };
        var id = Guid.NewGuid();

        Assert.Equal("document", await queries.Attachment(Pilot.Scope,
            $"{path}/_apis/wit/attachments/{id}?fileName=demo.html", default));

        Assert.Equal(1, api.Downloads);
        Assert.Equal($"{Pilot.Scope.Url}/_apis/wit/attachments/{id}?api-version=7.1", api.LastDownload);
    }

    private sealed class BoardResponses(bool linked, bool denied) : HttpMessageHandler, IEntraAccess
    {
        private readonly Guid project = Guid.NewGuid();
        public Guid Project => project;
        public string? LastDownload { get; private set; }
        private readonly Guid repo = Guid.NewGuid();
        public string SecondColumn { get; init; } = "Validate";
        public string? Pull { get; init; }
        public int PullReads { get; private set; }
        public int Downloads { get; private set; }
        public int PlanReads { get; private set; }
        public Task<string> Get(Guid tenant, CancellationToken ct) => Task.FromResult("fixture");
        public void Forget(Guid tenant) { }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath.Split("/_apis/").Last().ToLowerInvariant();
            if (path.StartsWith("wit/attachments/"))
            {
                Downloads++;
                LastDownload = request.RequestUri.AbsoluteUri;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("document") });
            }
            if (path.StartsWith("git/repositories/"))
            {
                PullReads++;
            }
            var linkedProject = Pull == "different project" ? Guid.NewGuid() : project;
            var ticket = new
            {
                id = 11,
                rev = 2,
                fields = new Dictionary<string, string>
                {
                    ["System.TeamProject"] = "proof",
                    ["System.WorkItemType"] = "User Story",
                    ["System.Title"] = "Find a book",
                    ["System.AreaPath"] = "proof",
                    ["System.IterationPath"] = "sprint",
                    ["System.State"] = "Active",
                    [Pilot.Board.Field] = "Build"
                },
                relations = Pull is not null ? new[]
                {
                    new { rel = "ArtifactLink", url = $"vstfs:///Git/PullRequestId/{linkedProject}%2F{repo}%2F6" },
                    new { rel = "Hyperlink", url = "https://example.invalid/demo" }
                } : linked ? new[] { new { rel = "Microsoft.VSTS.Common.TestedBy-Forward", url = Pilot.Scope.Url + "/_apis/wit/workitems/15" } } : []
            };
            if (path == "testplan/plans")
            {
                PlanReads++;
                Assert.Equal(HttpMethod.Get, request.Method);
                if (denied)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                }
            }
            object result = path switch
            {
                "work/boards/stories" => new
                {
                    id = Pilot.Board.Id,
                    name = "Stories",
                    fields = new { columnField = new { referenceName = Pilot.Board.Field } },
                    columns = new[] { "Build", SecondColumn }.Select((name, i) => new
                    {
                        id = Pilot.Board.Columns[i].Id,
                        name,
                        stateMappings = new Dictionary<string, string> { ["User Story"] = "Active" }
                    })
                },
                "work/teamsettings/teamfieldvalues" => new { values = new[] { new { value = "proof", includeChildren = false } } },
                "work/teamsettings/iterations" => new { value = new[] { new { path = "sprint", attributes = new { timeFrame = "current" } } } },
                "projects/proof" => new { id = project, name = "proof" },
                _ when path == $"git/repositories/{repo}/pullrequests/6" => new
                {
                    pullRequestId = Pull == "wrong response" ? 7 : 6,
                    status = "active",
                    title = "Read",
                    repository = new { name = "app", id = repo, project = new { id = project, name = "proof" } }
                },
                "wit/wiql" => new { workItems = new[] { new { id = 11 } } },
                "wit/workitemsbatch" => new { value = new[] { ticket } },
                "wit/workitems/11" => ticket,
                "testplan/plans" => new { value = Array.Empty<object>() },
                _ => throw new InvalidOperationException(path)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) });
        }
    }
}
