using System.Text.Json;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;
using StudioFlow.Application.Projects.RegisterProject;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Storage;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Projects;

public sealed partial class BootstrapTests
{
    private BootstrapProject OpenSetup() => new(peer.Adapter(), sessions,
        new SetupAccess(() => new AzureQueries(client, reads), TimeProvider.System),
        new RegisterProject(projects, folders), folders);

    private sealed class Folders : ICheckout
    {
        public Dictionary<string, string> Origins { get; } = [];
        public Task<string> Origin(string path, CancellationToken ct) =>
            Task.FromResult(Origins.GetValueOrDefault(path) ?? throw new FlowException("Missing checkout."));
        public bool HasFile(string path, string relative) => File.Exists(Path.Join(path, relative));
        public Task<string> Branch(string path, CancellationToken ct) => throw new InvalidOperationException();
        public bool CanRun(string path, string command) => throw new InvalidOperationException();
    }

    private string Code(string name)
    {
        var folder = Path.Join(scratch.Folder, name);
        folders.Origins.Add(folder, Pilot.Scope.Url + "/_git/" + name);
        return folder;
    }

    [Theory]
    [InlineData("path")]
    [InlineData("name")]
    [InlineData("prose")]
    [InlineData("extra")]
    public async Task Setup_ShouldRejectUnrelatedHistory_WhenTheReplyLooksLikeSetup(string mismatch)
    {
        peer.Reply = "Are you setting up a new Studio Flow project, or joining one your team already set up?";
        var draft = await Prepare();
        peer.Sent(draft.Invocation);
        var skill = new { type = "skill", name = SetupCodex.Skill, path = peer.Skill };
        var text = new { type = "text", text = draft.Invocation };
        peer.History = mismatch switch
        {
            "path" => [text, skill with { path = Path.Join(scratch.Folder, "other.md") }],
            "name" => [text, skill with { name = "another:bootstrap-project" }],
            "prose" => [text with { text = "Help me set up one project." }],
            _ => [text, skill, text]
        };
        await Assert.ThrowsAsync<FlowException>(() => setup.Link(peer.Thread, draft.Id, default));
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, choice, default));
        Assert.Empty(peer.Links);
        Assert.Equal(Guid.Empty, sessions.Current()!.Thread);
        Assert.Empty(reads.Urls);
        Assert.Empty(projects.List());
    }

    [Fact]
    public async Task Setup_ShouldResumeWithoutSending_WhenThePreviousVersionRecordedTheOriginalPrompt()
    {
        await Link();
        var old = sessions.Current()!;
        LocalFiles.Write(Path.Join(scratch.Folder, "setup", "active.json"),
            new LegacySession(old.Thread, old.Binding, old.Turn, null));
        var legacy = "$studio-flow:bootstrap-project Help me set up one project in Studio Flow. " +
            "Ask where I cloned the repository. Check things yourself as we go. Don't change anything yet.";
        peer.History = [new { type = "text", text = legacy }, new { type = "skill", name = SetupCodex.Skill, path = peer.Skill }];
        Assert.Equal(SetupState.Continue, (await OpenSetup().Handle(SetupAction.Resume, default)).State);
        peer.History = [new { type = "text", text = legacy + " edited" }];
        Assert.Equal(SetupState.WrongSession, (await setup.Handle(SetupAction.Resume, default)).State);
        ReadOnlyCalls();
    }

    [Fact]
    public async Task Setup_ShouldRegisterDistinctCodeRepos_WhenReturningToAnApprovedMultiRepoPreview()
    {
        var web = Code("web");
        var api = Code("api");
        var selected = choice with { Code = new() { ["web"] = web, ["api"] = api } };
        await Link();
        await setup.Propose(peer.Thread, selected, default);
        Assert.Empty(projects.List());
        Assert.Equal(3, reads.Urls.Count(url => url.Contains("/git/repositories/", StringComparison.Ordinal)));
        var resumed = OpenSetup();
        var review = Assert.IsType<ProjectReview>((await resumed.Handle(SetupAction.Check, default)).Review);
        Assert.Equal("trunk", review.Selection!.Map.Trunk);
        Assert.All(review.Selection.Map.Targets, t => Assert.Equal("main", t.Branch));
        var saved = await resumed.Register(review.Id, default);
        Assert.Equal(choice.Home, saved.Home);
        Assert.Equal(web, saved.TargetPath("web"));
        Assert.Equal(api, saved.TargetPath("api"));
        Assert.Equal(2, projects.Get(choice.Key).Map.Targets.Length);
        Assert.False(Directory.Exists(Path.Join(choice.Home, "studioflow")));
        ReadOnlyCalls();
    }

    [Theory]
    [InlineData("checkout")]
    [InlineData("other-project")]
    [InlineData("new-default")]
    [InlineData("missing")]
    public async Task Setup_ShouldKeepTheReviewWithoutSaving_WhenAnotherRepoChanges(string drift)
    {
        var api = Code("api");
        var selected = choice with { Code = new() { ["api"] = api } };
        await Link();
        await setup.Propose(peer.Thread, selected, default);
        var review = sessions.Current()!.Review!;
        if (drift == "checkout")
        {
            folders.Origins[api] = Pilot.Scope.Url + "/_git/web";
        }
        else if (drift == "missing")
        {
            folders.Origins.Remove(api);
        }
        else
        {
            reads.Problem = drift;
        }

        await Assert.ThrowsAsync<FlowException>(() => setup.Register(review.Id, default));
        Assert.Empty(projects.List());
        Assert.Equal(review.Id, sessions.Current()?.Review?.Id);
    }

    [Fact]
    public async Task Setup_ShouldReadTheTeamMapAndPreserveIt_WhenJoiningFromASecondCheckout()
    {
        var api = Code("api");
        var shared = Pilot.Work.Map with
        {
            Targets = [Pilot.Work.Map.Targets[0], new("service", folders.Origins[api], "release", "team/build.md", "node --test")]
        };
        var file = Path.Join(choice.Home, "studioflow", "projects", shared.Key + ".json");
        LocalFiles.Write(file, shared);
        var baseline = await File.ReadAllBytesAsync(file);
        var join = new ProjectChoice(shared.Key, choice.Home, Code: new() { ["service"] = api }, Join: true);
        await Link();
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, choice with { Key = shared.Key }, default));
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, join with { Scope = Pilot.Scope }, default));
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, join with { Code = new() { ["service"] = choice.Home } }, default));
        Assert.Empty(reads.Urls);
        await setup.Propose(peer.Thread, join, default);
        var review = sessions.Current()!.Review!;
        Assert.True(review.Choice.Join);
        Assert.Empty(projects.List());
        Assert.Equal(baseline, await File.ReadAllBytesAsync(file));

        LocalFiles.Write(file, shared with { Targets = [shared.Targets[0], shared.Targets[1] with { Workflow = "team/changed.md" }] });
        await Assert.ThrowsAsync<FlowException>(() => OpenSetup().Register(review.Id, default));
        Assert.Empty(projects.List());
        LocalFiles.Write(file, shared);
        var joined = await OpenSetup().Register(review.Id, default);
        Assert.Equal(choice.Home, joined.TargetPath("app"));
        Assert.Equal(api, joined.TargetPath("service"));
        Assert.Equal(JsonSerializer.Serialize(shared), JsonSerializer.Serialize(joined.Map));
        Assert.Equal(baseline, await File.ReadAllBytesAsync(file));
        ReadOnlyCalls();
    }

    [Fact]
    public async Task Setup_ShouldKeepTheSelectedHomeAndBoard_WhenTwoTeamsShareOneCodeCheckout()
    {
        var homeA = Code("home-a");
        var homeB = Code("web");
        var code = Code("api");
        var teamB = Pilot.Work.Map with
        {
            Key = "team-b",
            Name = "Team B",
            HomeRemote = folders.Origins[homeB],
            Targets = [new("service", folders.Origins[code], "main", "team/build.md", "node --test")]
        };
        var teamA = teamB with
        {
            Key = "team-a",
            Name = "Team A",
            HomeRemote = folders.Origins[homeA],
            Scope = Pilot.Scope with { Team = "team-a" }
        };
        var fileA = Path.Join(homeA, "studioflow", "projects", teamA.Key + ".json");
        var fileB = Path.Join(homeB, "studioflow", "projects", teamB.Key + ".json");
        LocalFiles.Write(fileA, teamA);
        LocalFiles.Write(fileB, teamB);
        var beforeA = await File.ReadAllBytesAsync(fileA);
        var beforeB = await File.ReadAllBytesAsync(fileB);
        await new RegisterProject(projects, folders).Join(homeA, teamA.Key, new() { ["service"] = code }, default);

        await Link();
        var join = new ProjectChoice(teamB.Key, homeB, Code: new() { ["service"] = code }, Join: true);
        await setup.Propose(peer.Thread, join, default);
        var review = sessions.Current()!.Review!;
        Assert.Equal(homeB, review.Selection!.Home);
        Assert.Equal(teamB.Scope.BoardUrl, review.Selection.Map.Scope.BoardUrl);
        await OpenSetup().Register(review.Id, default);

        var a = projects.Get(teamA.Key);
        var b = projects.Get(teamB.Key);
        Assert.Equal((homeA, teamA.Scope.BoardUrl, code), (a.Home, a.Map.Scope.BoardUrl, a.TargetPath("service")));
        Assert.Equal((homeB, teamB.Scope.BoardUrl, code), (b.Home, b.Map.Scope.BoardUrl, b.TargetPath("service")));
        Assert.Contains("/example/proof/team/_apis/work/boards/Stories", reads.Urls);
        Assert.Equal(beforeA, await File.ReadAllBytesAsync(fileA));
        Assert.Equal(beforeB, await File.ReadAllBytesAsync(fileB));
    }

    [Fact]
    public async Task Setup_ShouldPermitBrowsingOnly_WhenAJoinedCodeRepoHasNoLocalCheckout()
    {
        var shared = Pilot.Work.Map with
        {
            Targets = [new("service", Pilot.Scope.Url + "/_git/api", "main", "team/build.md", "node --test")]
        };
        LocalFiles.Write(Path.Join(choice.Home, "studioflow", "projects", shared.Key + ".json"), shared);
        var json = JsonSerializer.Serialize(new { key = shared.Key, home = choice.Home, join = true });
        var join = JsonSerializer.Deserialize<ProjectChoice>(json, LocalFiles.Json)!;
        await Link();
        await setup.Propose(peer.Thread, join, default);
        var review = sessions.Current()!.Review!;
        Assert.Empty(review.Selection!.Directories);
        var joined = await OpenSetup().Register(review.Id, default);
        Assert.Empty(joined.TargetPath("service"));
        Assert.Equal("team/build.md", Assert.Single(joined.Map.Targets).Workflow);
        var readiness = new StudioFlow.Application.Projects.CheckReadiness.CheckReadiness(folders);
        Assert.False((await readiness.Handle(joined, "service", default)).Ready);
    }

    [Theory]
    [InlineData("same")]
    [InlineData("code")]
    [InlineData("join")]
    public async Task Setup_ShouldRefuseTheAppCheckout_WhenSelectingHomeOrCode(string mode)
    {
        var folder = mode == "code" ? Code("web") : choice.Home;
        Directory.CreateDirectory(Path.Join(folder, "src/StudioFlow.Web"));
        await File.WriteAllTextAsync(Path.Join(folder, "StudioFlow.slnx"), "");
        await File.WriteAllTextAsync(Path.Join(folder, "src/StudioFlow.Web/StudioFlow.Web.csproj"), "");
        var selected = mode switch
        {
            "join" => new ProjectChoice(choice.Key, folder, Join: true),
            "code" => choice with { Code = new() { ["web"] = folder } },
            _ => choice
        };
        await Link();
        var error = await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, selected, default));
        Assert.Contains("runs Studio Flow", error.Message);
        Assert.Empty(reads.Urls);
        Assert.Empty(projects.List());
        Assert.Null(sessions.Current()?.Review);
    }

    [Fact]
    public async Task Setup_ShouldStopBeforeBoardReads_WhenTheSharedProjectIsMissingOrTheOriginIsOutOfScope()
    {
        await Link();
        var join = new ProjectChoice("unknown", choice.Home, Join: true);
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, join, default));
        var api = Code("api");
        folders.Origins[api] = "https://dev.azure.com/example/other/_git/api";
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, choice with { Code = new() { ["api"] = api } }, default));
        Assert.Null(sessions.Current()?.Review);
        Assert.Empty(reads.Urls);
        Assert.Empty(projects.List());
    }
}
