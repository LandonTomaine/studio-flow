using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;
using StudioFlow.Application.Projects.RegisterProject;
using StudioFlow.Infrastructure;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Storage;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Projects;

public sealed partial class BootstrapTests : IDisposable
{
    private readonly RunnerFixture scratch = new();
    private readonly SetupChannel peer;
    private readonly SetupStore sessions;
    private readonly ProjectFiles projects;
    private readonly ProjectChoice choice;
    private readonly StudioReads reads = new();
    private readonly Folders folders = new();
    private readonly HttpClient client;
    private readonly BootstrapProject setup;

    public BootstrapTests()
    {
        var local = new LocalFiles(scratch.Folder);
        sessions = new SetupStore(local);
        projects = new ProjectFiles(local);
        peer = new SetupChannel(scratch.Folder);
        peer.Prepare();
        client = new HttpClient(reads);
        choice = new("guided", scratch.Folder, "Example", Pilot.Scope);
        folders.Origins.Add(choice.Home, Pilot.Remote);
        setup = OpenSetup();
    }

    public void Dispose()
    {
        client.Dispose();
        scratch.Dispose();
    }

    [Theory]
    [InlineData("offline", SetupState.Unavailable)]
    [InlineData("signed-out", SetupState.SignIn)]
    [InlineData("site", SetupState.SiteUnavailable)]
    [InlineData("folder", SetupState.Unavailable)]
    [InlineData("missing", SetupState.Install)]
    [InlineData("disabled", SetupState.Enable)]
    [InlineData("repo-only", SetupState.Unavailable)]
    [InlineData("stale", SetupState.Update)]
    [InlineData("another-path", SetupState.Update)]
    public async Task Setup_ShouldWithholdStart_WhenTheLocalSkillIsNotVerified(string reason, SetupState expected)
    {
        switch (reason)
        {
            case "offline":
                peer.Connected = false;
                break;
            case "signed-out":
                peer.SignedIn = false;
                break;
            case "site":
                peer.Healthy = false;
                break;
            case "folder":
                peer.OtherFolder = scratch.Folder;
                break;
            case "missing":
                peer.Installed = false;
                break;
            case "disabled":
                peer.Enabled = false;
                break;
            case "repo-only":
                peer.WrongScope = true;
                break;
            case "stale":
                File.AppendAllText(peer.Skill, "changed");
                break;
            case "another-path":
                peer.OtherSkill = Path.Join(scratch.Folder, "SKILL.md");
                break;
        }
        Assert.Equal(expected, (await setup.Handle(SetupAction.Start, default)).State);
        Assert.DoesNotContain(peer.Calls, entry => entry.Method.EndsWith("/start", StringComparison.Ordinal));
        Assert.Null(sessions.Current());
        Assert.Empty(peer.Links);
        Assert.Empty(reads.Urls);
    }

    [Fact]
    public async Task Setup_ShouldRequestOnlyInstallation_WhenThePluginIsMissing()
    {
        peer.Installed = false;
        Assert.Equal(SetupState.Install, (await setup.Handle(SetupAction.Install, default)).State);
        var path = Path.Join(peer.Folder, ".agents", "plugins", "marketplace.json");
        Assert.Equal("codex://plugins/studio-flow?marketplacePath=" + Uri.EscapeDataString(path), Assert.Single(peer.Links));
        peer.Installed = true;
        Assert.Equal(SetupState.Ready, (await setup.Handle(SetupAction.Install, default)).State);
        Assert.Single(peer.Links);
        Assert.DoesNotContain(peer.Calls, x => x.Method is not ("account/read" or "skills/list"));
        Assert.Null(sessions.Current());
    }

    private async Task<SetupDraft> Prepare()
    {
        Assert.Equal(SetupState.Draft, (await setup.Handle(SetupAction.Start, default)).State);
        return Assert.IsType<SetupDraft>(sessions.Current()?.Draft);
    }

    private async Task Link()
    {
        var draft = await Prepare();
        peer.Sent(draft.Invocation);
        await setup.Link(peer.Thread, draft.Id, default);
    }

    private void ReadOnlyCalls()
    {
        Assert.All(peer.Calls, call => Assert.True(call.Method is "account/read" or "skills/list" or "thread/read" or "thread/turns/list"));
        Assert.All(peer.Calls.Where(c => c.Method == "skills/list"), call =>
        {
            Assert.True(call.Parameters.GetProperty("forceReload").GetBoolean());
            Assert.Equal(peer.Folder, Assert.Single(call.Parameters.Rows("cwds")).GetString());
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Setup_ShouldPrepareCopyTextWithoutLaunching_WhenDesktopIsAvailableOrOffline(bool desktop)
    {
        peer.Desktop = desktop;
        Assert.Equal(SetupState.Ready, (await setup.Handle(SetupAction.Check, default)).State);
        var draft = await Prepare();
        var session = sessions.Current()!;
        Assert.Equal(Guid.Empty, session.Thread);
        Assert.Null(session.Turn);
        Assert.Null(session.Review);
        Assert.Equal($"$studio-flow:bootstrap-project \"{draft.Reference}\"", draft.Invocation);
        Assert.Equal(peer.Folder, draft.Folder);
        Assert.False(peer.Adapter().Open(SetupAction.Start, session));
        Assert.Empty(peer.Links);
        Assert.DoesNotContain("test-account", draft.Invocation);
        var facts = LocalFiles.Read<JsonElement>(draft.Reference);
        Assert.Equal("http://127.0.0.1:5311", facts.Text("site"));
        Assert.Equal(peer.Folder, facts.Text("workspace"));
        Assert.Equal(scratch.Folder, facts.Text("STUDIOFLOW_DATA"));
        Assert.DoesNotContain("test-account", facts.GetRawText());
        foreach (var action in new[] { SetupAction.Check, SetupAction.Resume, SetupAction.Start, SetupAction.Retry })
        {
            Assert.Equal(draft, (await OpenSetup().Handle(action, default)).Draft);
        }

        Assert.Empty(peer.Links);
        Assert.All(peer.Calls, call => Assert.True(call.Method is "account/read" or "skills/list"));
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, choice, default));
        await Assert.ThrowsAsync<FlowException>(() => setup.Link(peer.Thread, Guid.NewGuid(), default));
        await Assert.ThrowsAsync<FlowException>(() => setup.Link(Guid.Empty, draft.Id, default));
        Assert.Empty(reads.Urls);
        Assert.Empty(projects.List());
        ReadOnlyCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Setup_ShouldResumeOnlyTheUserSentConversation_WhenTheSkillIsTextOrStructured(bool structured)
    {
        var draft = await Prepare();
        peer.Sent(draft.Invocation, structured);
        peer.Command = OperatingSystem.IsWindows()
            ? $"\"C:\\Program Files\\PowerShell\\7\\pwsh.exe\" -Command \"{peer.Read}\""
            : $"/bin/zsh -lc \"{peer.Read}\"";
        Assert.Equal(SetupState.Draft, (await setup.Handle(SetupAction.Check, default)).State);
        await setup.Link(peer.Thread, draft.Id, default);
        var saved = sessions.Current()!;
        Assert.Equal(peer.Thread, saved.Thread);
        Assert.Equal("first", saved.Turn);
        var again = OpenSetup();
        Assert.Equal(SetupState.Continue, (await again.Handle(SetupAction.Start, default)).State);
        Assert.Empty(peer.Links);
        Assert.Equal(SetupState.Continue, (await again.Handle(SetupAction.Resume, default)).State);
        Assert.Equal($"codex://threads/{peer.Thread:D}", Assert.Single(peer.Links));
        Assert.All(peer.Calls.Where(c => c.Method == "thread/read"), c =>
        {
            Assert.Equal(peer.Thread, c.Parameters.GetProperty("threadId").GetGuid());
            Assert.False(c.Parameters.GetProperty("includeTurns").GetBoolean());
        });
        Assert.All(peer.Calls.Where(c => c.Method == "thread/turns/list"), c =>
        {
            Assert.Equal(peer.Thread, c.Parameters.GetProperty("threadId").GetGuid());
            Assert.Equal(1, c.Parameters.Number("limit"));
            Assert.Equal("asc", c.Parameters.Text("sortDirection"));
            Assert.Equal("full", c.Parameters.Text("itemsView"));
        });
        peer.Turn = "substitute";
        Assert.Equal(SetupState.WrongSession, (await again.Handle(SetupAction.Resume, default)).State);
        peer.Turn = "first";
        peer.User = "different";
        Assert.Equal(SetupState.WrongSession, (await again.Handle(SetupAction.Resume, default)).State);
        Assert.Single(peer.Links);
        ReadOnlyCalls();
    }

    [Fact]
    public async Task Setup_ShouldRegisterOnlyTheReviewedProject_WhenTheSameAccountStillHasAccess()
    {
        await Link();
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(Guid.NewGuid(), choice, default));
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, choice with { Scope = Pilot.Scope with { Project = "wrong" } }, default));
        Assert.Empty(reads.Urls);
        await setup.Propose(peer.Thread, choice, default);
        var review = Assert.IsType<ProjectReview>((await setup.Handle(SetupAction.Check, default)).Review);
        Assert.Equal("Pilot developer", review.Account);
        Assert.Equal("trunk", review.Selection?.Map.Trunk);
        Assert.Equal(5, reads.Urls.Count);
        Assert.Empty(projects.List());
        await Assert.ThrowsAsync<FlowException>(() => setup.Register(Guid.NewGuid(), default));
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, choice with { Key = "different" }, default));
        reads.User = Guid.NewGuid();
        await Assert.ThrowsAsync<FlowException>(() => setup.Register(review.Id, default));
        Assert.Empty(projects.List());
        await setup.Propose(peer.Thread, choice, default);
        var latest = sessions.Current()!.Review!;
        await Assert.ThrowsAsync<FlowException>(() => setup.Register(review.Id, default));
        var reference = sessions.Current()!.Draft!.Reference;
        var saved = await setup.Register(latest.Id, default);
        Assert.False(File.Exists(reference));
        Assert.Equal(choice.Scope, saved.Map.Scope);
        Assert.Equal(Pilot.Remote, Assert.Single(saved.Map.Targets).Remote);
        Assert.Equal(saved.Home, saved.TargetPath("app"));
        Assert.Null(sessions.Current());
        await Assert.ThrowsAsync<FlowException>(() => setup.Register(latest.Id, default));
        Assert.Single(projects.List());
    }

    [Fact]
    public async Task Setup_ShouldKeepAllIterations_WhenTheTeamHasNoCurrentSprint()
    {
        await Link();
        reads.Problem = "no-current-sprint";
        var allIterations = choice with { Scope = Pilot.Scope with { Iteration = "*" } };

        await setup.Propose(peer.Thread, allIterations, default);
        var review = Assert.IsType<ProjectReview>((await setup.Handle(SetupAction.Check, default)).Review);
        Assert.Empty(projects.List());
        var saved = await setup.Register(review.Id, default);

        Assert.Equal("*", saved.Map.Scope.Iteration);
        Assert.Equal(Pilot.Scope.Area, saved.Map.Scope.Area);
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("board")]
    [InlineData("account")]
    [InlineData("access")]
    [InlineData("directory")]
    public async Task Setup_ShouldKeepTheConversationAndStopBeforeSaving_WhenAccessCannotBeVerified(string problem)
    {
        await Link();
        reads.Problem = problem;
        var error = await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, choice, default));
        Assert.DoesNotContain("private-value", error.Message);
        if (problem == "directory")
        {
            Assert.True(error.Denied);
            Assert.Contains("different directory", error.Message);
            Assert.Empty(reads.Urls);
        }
        if (problem is "identity" or "account" or "access")
        {
            Assert.True(error.Denied);
            Assert.Contains("directory", error.Message);
            Assert.DoesNotContain("publication", error.Message);
        }
        Assert.Null(sessions.Current()!.Review);
        Assert.Empty(projects.List());
        reads.Problem = "";
        await setup.Propose(peer.Thread, choice, default);
        Assert.NotNull(sessions.Current()?.Review);
        ReadOnlyCalls();
    }

    private sealed class StudioReads : HttpMessageHandler, IEntraAccess
    {
        private readonly Guid org = Guid.NewGuid(), project = Guid.NewGuid(), repository = Guid.NewGuid();
        private readonly Guid api = Guid.NewGuid(), web = Guid.NewGuid();
        internal Guid User = Guid.NewGuid();
        internal string Problem = "";
        internal readonly List<string> Urls = [];

        public void Forget(Guid tenant) => Assert.Equal(Pilot.Scope.Tenant, tenant);
        public Task<string> Get(Guid tenant, CancellationToken ct)
        {
            Assert.Equal(Pilot.Scope.Tenant, tenant);
            if (Problem == "directory")
            {
                AzureCli.ReadResult(new(0, JsonSerializer.Serialize(new { tenant = Guid.NewGuid(), accessToken = "private-value" })), tenant, DateTimeOffset.UtcNow);
            }

            return Task.FromResult("private-value");
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("private-value", request.Headers.Authorization?.Parameter);
            var url = request.RequestUri!.AbsolutePath;
            Urls.Add(url);
            if (Problem == "access")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            }

            object reply = url switch
            {
                "/example/_apis/connectionData" => new
                {
                    instanceId = org,
                    authenticatedUser = new { id = User, isActive = true, providerDisplayName = "Pilot developer" },
                    authorizedUser = new { id = Problem == "account" ? Guid.NewGuid() : User }
                },
                "/example/proof/_apis/git/repositories/reader" => new
                {
                    id = repository,
                    project = new { id = project, name = "proof" },
                    webUrl = Problem == "identity" ? Pilot.Remote + "-other" : Pilot.Remote,
                    name = "reader",
                    defaultBranch = "refs/heads/trunk"
                },
                "/example/proof/_apis/git/repositories/api" or "/example/proof/_apis/git/repositories/web" => new
                {
                    id = url.EndsWith("/api", StringComparison.Ordinal) ? api : web,
                    project = new { id = Problem == "other-project" ? Guid.NewGuid() : project, name = "proof" },
                    webUrl = "https://dev.azure.com" + url.Replace("/_apis/git/repositories/", "/_git/", StringComparison.Ordinal),
                    name = url.Split('/')[^1],
                    defaultBranch = Problem == "new-default" ? "refs/heads/changed" : "refs/heads/main"
                },
                "/example/proof/team/_apis/work/boards/Stories" => new
                {
                    id = Pilot.Board.Id,
                    name = Problem == "board" ? "wrong" : "Stories",
                    fields = new { columnField = new { referenceName = Pilot.Board.Field } },
                    columns = Pilot.Board.Columns.Select(c => new { id = c.Id, name = c.Name, stateMappings = new Dictionary<string, string> { ["User Story"] = "Active" } })
                },
                "/example/proof/team/_apis/work/teamsettings/teamfieldvalues" => new { values = new[] { new { value = "proof", includeChildren = false } } },
                "/example/proof/team/_apis/work/teamsettings/iterations" => new { value = new[] { new { path = "sprint", attributes = new { timeFrame = Problem == "no-current-sprint" ? "past" : "current" } } } },
                _ => throw new InvalidOperationException(url)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(reply) });
        }
    }
}
