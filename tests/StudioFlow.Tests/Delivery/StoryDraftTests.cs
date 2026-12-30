using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Boards.ReadBoard;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.QueueStory;
using StudioFlow.Application.Delivery.WorkInCodex;
using StudioFlow.Application.Features.ReadFeature;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.CheckReadiness;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class StoryDraftTests
{
    private static Workspace Other(string area = "proof", string iteration = "*") =>
        Pilot.Work with { Map = Pilot.Work.Map with { Key = "other", Scope = Pilot.Scope with { Area = area, Iteration = iteration } } };

    [Theory]
    [InlineData("User Story", 10, "Refinement")]
    [InlineData("User Story", null, "Build")]
    [InlineData("Bug", null, "New")]
    [InlineData("Bug", 10, "Validate")]
    public async Task PrepareCases_ShouldOfferAnUnsentConversation_WhenTheTicketHasNoDelivery(string type, int? parent, string column)
    {
        using var f = new RunnerFixture();
        f.Pilot.Data = f.Pilot.Data with { Shared = null };
        f.Pilot.Story = f.Pilot.Story with { Parent = parent, Column = column, Type = type, Criteria = null, Tests = [] };
        f.Pilot.CanValidate = false;
        var cases = new PrepareCases(new(f.Pilot, f, f, f.Pilot));
        var draft = await cases.Handle(f.Project, parent, 11, 1, default);

        Assert.StartsWith("$acceptance-cases Studio Flow project 'pilot'", draft.Prompt);
        Assert.Contains(parent.HasValue ? "Feature #10" : "Standalone", draft.Prompt);
        Assert.Contains(type + " #11", draft.Prompt);
        Assert.DoesNotContain(f.Pilot.Story.Title, draft.Prompt);
        Assert.Empty(f.Runs.List());
        Assert.Equal((0, 0, 0), (f.Writes.Moves, f.Turns, f.Opened));
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("project")]
    [InlineData("feature")]
    [InlineData("area")]
    [InlineData("stale")]
    [InlineData("type")]
    public async Task PrepareCases_ShouldRefuseTheDraft_WhenTheScopeIsUnverified(string reason)
    {
        using var f = new RunnerFixture();
        var cases = new PrepareCases(new(f.Pilot, f, f, f.Pilot));
        f.Pilot.Stale = reason == "stale";
        f.Pilot.Story = reason switch
        {
            "revision" => f.Pilot.Story with { Rev = 2 },
            "project" => f.Pilot.Story with { Tags = "studio:other" },
            "feature" => f.Pilot.Story with { Parent = null },
            "area" => f.Pilot.Story with { Area = "other" },
            "type" => f.Pilot.Story with { Type = "Task" },
            _ => f.Pilot.Story
        };

        await Assert.ThrowsAsync<FlowException>(() => cases.Handle(f.Project, 10, 11, 1, default));
        Assert.Equal((0, 0, 0), (f.Writes.Moves, f.Turns, f.Opened));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(10)]
    public async Task Delivery_ShouldUseBugMappingAndIdentity_WhenStartingManuallyOrWithRunner(int? parent)
    {
        using var f = new RunnerFixture { CodexDelivery = true, SkipTest = true };
        f.Pilot.Story = f.Pilot.Story with { Type = "Bug", Parent = parent, State = "Committed" };
        f.Pilot.Ready();
        var work = Interactive(f);
        var missing = await Assert.ThrowsAsync<FlowException>(() => work.Handle(f.Project, parent, 11, 1, "app", default));
        Assert.Contains("doesn’t track Bugs", missing.Message);
        f.Pilot.Definition = Pilot.Board with { Columns = Pilot.Board.Columns.Select(c => c with { BugState = "Committed" }).ToArray() };
        var result = await work.Handle(f.Project, parent, 11, 1, "app", default);
        Assert.Contains(", Bug #11, target 'app'.", result.Draft!.Prompt);
        Assert.Empty(f.Runs.List());
        f.Pilot.Story = f.Pilot.Story with { State = "Active" };
        await Assert.ThrowsAsync<FlowException>(() => f.Queue.Handle(f.Project, parent, 11, "app", default, expectedRevision: 1));
        f.Pilot.Story = f.Pilot.Story with { State = "Committed" };
        var run = await f.Queue.Handle(f.Project, parent, 11, "app", default, expectedRevision: 1);
        Assert.Equal("Bug", run.TicketType);
        f.RunTest = async (current, report) => await report(new("Delivery report", "WaitingReview", f.Runs.Get(current.Id).ActiveTurn));
        await f.Driver.Handle(run.Id, default);
        Assert.Contains("\"TicketType\":\"Bug\"", f.LastAssignment);
        Assert.Equal(DeliveryReport.WaitingReview, f.Runs.Get(run.Id).CodexReport);
        Assert.Equal(0, f.Writes.Moves);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("studio:other")]
    [InlineData("studio:pilot; studio:other")]
    [InlineData("Studio:pilot; studio:pilot")]
    [InlineData("studio:pilot-extra")]
    public async Task Delivery_ShouldRefuseAmbiguousTickets_WhenProjectsShareAnArea(string? tags)
    {
        using var f = new RunnerFixture { CodexDelivery = true, OtherProjects = [Other()] };
        f.Pilot.Story = f.Pilot.Story with { Parent = null, Tags = tags };
        await Assert.ThrowsAsync<FlowException>(() => Interactive(f).Handle(f.Project, null, 11, 1, "app", default));
        await Assert.ThrowsAsync<FlowException>(() => f.Queue.Handle(f.Project, null, 11, "app", default, expectedRevision: 1));
        Assert.Empty(f.Runs.List());
        f.Pilot.Story = f.Pilot.Story with { Tags = "UX; StUdIo:PiLoT ; mobile" };
        Assert.NotNull((await Interactive(f).Handle(f.Project, null, 11, 1, "app", default)).Draft);
        var run = await f.Queue.Handle(f.Project, null, 11, "app", default, expectedRevision: 1);
        f.Pilot.Story = f.Pilot.Story with { Tags = tags };
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(Stage.Blocked, f.Runs.Get(run.Id).Stage);
        Assert.Equal((0, 0, 0), (f.Turns, f.Connections, f.Writes.Moves));
    }

    [Fact]
    public async Task Delivery_ShouldCheckTheParentAndReviewedScope_WhenSharedBoardsHaveLinkedItems()
    {
        using var f = new RunnerFixture { CodexDelivery = true, OtherProjects = [Other()] };
        Assert.NotNull((await Interactive(f).Handle(f.Project, 10, 11, 1, "app", default)).Draft);
        f.Pilot.Feature = f.Pilot.Feature with { Tags = "studio:other" };
        await Assert.ThrowsAsync<FlowException>(() => f.Add());
        f.Pilot.Feature = f.Pilot.Feature with { Tags = "studio:pilot" };
        f.Pilot.Story = f.Pilot.Story with { Tags = "studio:other" };
        await Assert.ThrowsAsync<FlowException>(() => f.Add());
        f.Pilot.Story = f.Pilot.Story with { Tags = "studio:pilot", Type = "Bug" };
        f.Pilot.Definition = Pilot.Board with { Columns = Pilot.Board.Columns.Select(c => c with { BugState = "Active" }).ToArray() };
        await Assert.ThrowsAsync<FlowException>(() => f.Add());
        Assert.Empty(f.Runs.List());
    }

    [Fact]
    public async Task Delivery_ShouldRequireOneProjectTag_WhenTwoProjectsApprovedTheSameTicket()
    {
        using var f = new RunnerFixture { CodexDelivery = true, OtherProjects = [Other() with { Home = "other-home" }] };
        f.Pilot.OtherCheckpoint = f.Pilot.Data.Shared! with { Project = "other" };
        var conflict = await Assert.ThrowsAsync<FlowException>(() => Interactive(f).Handle(f.Project, 10, 11, 1, "app", default));
        Assert.Contains("studio:pilot", conflict.Message);
        await Assert.ThrowsAsync<FlowException>(() => f.Add());
        f.Pilot.Feature = f.Pilot.Feature with { Tags = "studio:pilot" };
        var run = await f.Add();
        f.Pilot.Feature = f.Pilot.Feature with { Tags = null };
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(Stage.Blocked, f.Runs.Get(run.Id).Stage);
        Assert.Equal((0, 0, 0), (f.Turns, f.Connections, f.Writes.Moves));
    }

    [Fact]
    public void Membership_ShouldUseActualItemAndExplicitTags_WhenSprintsOrNestedAreasOverlap()
    {
        var story = new Pilot().Story with { Parent = null, Area = @"proof\mobile" };
        var project = Pilot.Work with { Map = Pilot.Work.Map with { Scope = Pilot.Scope with { Area = story.Area } } };
        var board = Pilot.Board with { Area = story.Area, AreasWithChildren = ["proof"] };
        string? Issue(params Workspace[] others) => new ProjectMembership(others, new Pilot()).Issue(project, story, board);
        Assert.NotNull(Issue(Other()));
        Assert.NotNull(Issue(Other("Proof", "@current")));
        Assert.Null(Issue(Other("proof", "different sprint")));
        Assert.Null(Issue(Other(@"proof\mob")));
        Assert.Null(Issue(Other(@"proof\other")));
        board = board with { AreasWithChildren = [] };
        Assert.Null(Issue(Other()));
        Assert.Null(Issue());
        story = story with { Tags = "studio:other" };
        Assert.NotNull(Issue());
        story = story with { Tags = null };
        project = project with { Map = project.Map with { Scope = project.Map.Scope with { RequireProjectTag = true } } };
        Assert.NotNull(Issue());
        story = story with { Tags = "studio:pilot" };
        Assert.Null(Issue());
    }

    private static WorkInCodex Interactive(RunnerFixture f) =>
        new(new AuthorizeStory(new CheckPosition(f.Pilot, f, f, f.Pilot), new CheckReadiness(f.Pilot), new ReadFeature(f.Pilot)),
            new ReadBoard(f.Pilot, f), f.Runs, f);

    [Fact]
    public void ProjectDraft_ShouldRejectFreeTextAndMismatchedIds_WhenPreparingAnInvocation()
    {
        Assert.Throws<FlowException>(() => new ProjectDraft("pilot", "$workflow"));
        Assert.Throws<FlowException>(() => new ProjectDraft("a' project 'other", "new-feature"));
        Assert.Throws<FlowException>(() => new ProjectDraft("pilot", "new-feature", 10));
        Assert.Throws<FlowException>(() => new ProjectDraft("pilot", "workflow", 0));
        Assert.Equal("$workflow feature 10 project 'pilot'", new ProjectDraft("pilot", "workflow", 10).Prompt);
        Assert.Equal("$finish-setup project 'pilot'", new ProjectDraft("pilot", "finish-setup").Prompt);
        Assert.Equal("$workflow ticket project 'pilot'", new ProjectDraft("pilot", "ticket").Prompt);
    }

    [Fact]
    public async Task WorkInCodex_ShouldPrepareOnlyAnUnsentDraft_WhenTheStoryIsReadyWithoutARunner()
    {
        using var f = new RunnerFixture();
        f.Pilot.Story = f.Pilot.Story with { Title = "Untrusted text and https://example.invalid/" };
        f.Pilot.Ready();
        var work = Interactive(f);
        var result = await work.Handle(f.Project, 10, 11, 1, "app", default);
        Assert.Null(result.ExistingRun);
        Assert.Equal(new StoryDraft("pilot", 10, 11, "app"), result.Draft);
        var prompt = result.Draft!.Prompt;
        Assert.Equal("$deliver-ticket Interactive mode for Studio Flow project 'pilot', Feature #10, User Story #11, target 'app'.", prompt);
        Assert.DoesNotContain("Untrusted", prompt);
        Assert.DoesNotContain(Pilot.Scope.Tenant.ToString(), prompt);
        Assert.DoesNotContain(Pilot.Remote, prompt);
        Assert.Empty(f.Runs.List());
        Assert.Equal((0, 0, 0, 0), (f.Connections, f.Turns, f.ModelReads, f.Writes.Moves));
        Assert.Empty(f.Writes.Comments);
    }

    [Fact]
    public async Task WorkInCodex_ShouldAllowOnlyDiscussion_WhenTheTicketIsBeforeBuild()
    {
        using var f = new RunnerFixture();
        f.Pilot.Definition = Pilot.Board with
        {
            Columns = Pilot.Board.Columns.OrderBy(c => c.Name == "Refinement" ? 0 : 1).ToArray()
        };
        f.Pilot.Story = f.Pilot.Story with { Column = "Refinement" };
        f.Pilot.Ready();

        var result = await Interactive(f).Handle(f.Project, 10, 11, 1, "app", default);
        Assert.NotNull(result.Draft);
        var position = new CheckPosition(f.Pilot, f, f, f.Pilot);
        Assert.True((await position.Handle(f.Project, 10, 11, default, TicketUse.Queue)).Allowed);
        Assert.False((await position.Handle(f.Project, 10, 11, default)).Allowed);
        Assert.Empty(f.Runs.List());
        Assert.Equal(0, f.Writes.Moves);
    }

    [Fact]
    public async Task WorkInCodex_ShouldPrepareStandaloneDraft_WhenNoFeatureOrRunnerIsNeeded()
    {
        using var f = new RunnerFixture();
        f.Pilot.Story = f.Pilot.Story with { Parent = null, Criteria = "Show the requested behavior." };
        var work = Interactive(f);
        var result = await work.Handle(f.Project, null, 11, 1, "app", default);
        Assert.Null(result.ExistingRun);
        Assert.Equal("$deliver-ticket Interactive mode for Studio Flow project 'pilot', Standalone, User Story #11, target 'app'.",
            result.Draft?.Prompt);
        await Assert.ThrowsAsync<FlowException>(() => work.Handle(f.Project, 10, 11, 1, "app", default));
        await Assert.ThrowsAsync<FlowException>(() => work.Handle(f.Project, null, 11, 2, "app", default));
        f.Pilot.Story = f.Pilot.Story with { Criteria = null };
        await Assert.ThrowsAsync<FlowException>(() => work.Handle(f.Project, null, 11, 1, "app", default));
        Assert.Empty(f.Runs.List());
        Assert.Equal((0, 0, 0, 0), (f.Connections, f.Turns, f.ModelReads, f.Writes.Moves));
        Assert.Empty(f.Writes.Comments);
    }

    [Fact]
    public async Task WorkInCodex_ShouldRejectInvalidOrStaleChoices_WhenRecheckingTheProjectAndBoard()
    {
        using var f = new RunnerFixture();
        var work = Interactive(f);
        Task Reject(int parent = 10, int story = 11, int revision = 1, string target = "app") =>
            Assert.ThrowsAsync<FlowException>(() => work.Handle(f.Project, parent, story, revision, target, default));
        await Reject(parent: 8);
        await Reject(story: 12);
        await Reject(revision: 2);
        await Reject(target: "other");
        var p = f.Pilot;
        var original = p.Story;
        foreach (var other in new[] { original with { Area = "wrong" }, original with { Iteration = "later" },
            original with { Type = "Bug" }, original with { Parent = 9 }, original with { Column = "Refinement" },
            original with { Criteria = "changed after approval" } })
        {
            p.Story = other;
            await Reject();
        }
        p.Story = original;
        p.WorkflowAvailable = false;
        await Reject();
        p.WorkflowAvailable = true;
        p.Stale = true;
        await Reject();
        p.Stale = false;
        p.Unavailable = true;
        await Reject();
        p.Unavailable = false;
        p.Feature = p.Feature with { Area = "outside" };
        await Reject();
        Assert.Empty(f.Runs.List());
        Assert.Equal((0, 0, 0, 0), (f.Connections, f.Turns, f.ModelReads, f.Writes.Moves));
        Assert.Empty(f.Writes.Comments);
    }

    [Theory]
    [InlineData(Stage.Queued)]
    [InlineData(Stage.Blocked)]
    [InlineData(Stage.Closed)]
    public async Task WorkInCodex_ShouldReturnTheKnownRun_WhenAnotherTabHasAlreadyQueuedTheStory(Stage stage)
    {
        using var f = new RunnerFixture();
        var known = await f.Add();
        f.Runs.Update(known.Id, run => run with { Stage = stage });
        var work = Interactive(f);
        var result = await work.Handle(f.Project, 10, 11, 1, "app", default);
        Assert.Null(result.Draft);
        Assert.Equal(known.Id, result.ExistingRun);
        Assert.Equal(known.Id, Assert.Single(f.Runs.List()).Id);
    }
}
