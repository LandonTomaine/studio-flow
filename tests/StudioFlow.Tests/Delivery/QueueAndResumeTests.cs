using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class QueueAndResumeTests
{
    [Fact]
    public async Task QueueStory_ShouldIsolateScopes_WhenTwoProjectsShareOneInstallation()
    {
        using var tax = new RunnerFixture();
        using var auth = new RunnerFixture(tax.Folder);
        static void Configure(RunnerFixture f, string key, string project, string iteration)
        {
            var scope = Pilot.Scope with { Project = project, Team = key + " Team", Area = project + "\\" + key, Iteration = iteration };
            string remote = scope.Url + "/_git/" + key;
            var map = Pilot.Work.Map with
            {
                Key = key,
                Scope = scope,
                HomeRemote = remote,
                Targets = [Pilot.Work.Map.Targets[0] with { Remote = remote }]
            };
            f.Project = new(map, key, new() { ["app"] = key });
            f.Pilot.Map = map;
            f.Pilot.Definition = Pilot.Board with { Id = Guid.NewGuid(), Area = scope.Area, Iteration = iteration };
            f.Pilot.Story = f.Pilot.Story with { Area = scope.Area, Iteration = iteration };
            f.Pilot.Feature = f.Pilot.Feature with { Area = scope.Area, Iteration = iteration };
            f.Pilot.Ready();
        }
        Configure(tax, "tax-forms", "ABC", "Sprint 4");
        Configure(auth, "auth-framework", "456", "Sprint 7");
        var first = await tax.Add();
        var local = auth.Pilot.Story;
        foreach (var foreign in new[] { tax.Pilot.Story, local with { Iteration = tax.Pilot.Story.Iteration } })
        {
            auth.Pilot.Story = foreign;
            var position = await new CheckPosition(auth.Pilot, auth, auth, auth.Pilot).Handle(auth.Project, 10, 11, default);
            Assert.False(position.Allowed);
            var error = await Assert.ThrowsAsync<FlowException>(auth.Add);
            Assert.Contains("area or iteration", error.Message);
            Assert.Single(tax.Runs.List());
        }
        auth.Pilot.Story = local;
        var second = await auth.Add();
        Assert.Equal(2, tax.Runs.List().Count);
        Assert.Equal(tax.Project.Map.Scope, tax.Pilot.LastScope);
        Assert.Equal(auth.Project.Map.Scope, auth.Pilot.LastScope);
        Assert.Equal("ABC", first.Policy!.Scope.Project);
        Assert.Equal("456", second.Policy!.Scope.Project);
        Assert.NotEqual(first.Policy.Board, second.Policy.Board);
        Assert.NotEqual(first.Remote, second.Remote);
        Assert.Equal(0, tax.Turns + auth.Turns);
    }

    [Theory]
    [InlineData("Build")]
    [InlineData("Validate")]
    [InlineData("Sign-off")]
    [InlineData("Sign Off")]
    public async Task QueueStory_ShouldRequireManualQueueing_WhenColumnIsEligible(string column)
    {
        using var f = new RunnerFixture();
        f.Pilot.Story = f.Pilot.Story with { Column = column };
        Assert.Empty(f.Runs.List());
        var run = await f.Add();
        Assert.Equal(Stage.Queued, run.Stage);
        Assert.Equal(0, f.Turns);
        await Assert.ThrowsAsync<FlowException>(f.Add);
        Assert.Single(f.Runs.List());
    }

    [Theory]
    [InlineData("Validate")]
    [InlineData("Sign-off")]
    [InlineData("Sign Off")]
    public async Task QueueStory_ShouldRequireFreshSelection_WhenAFeatureTicketChangesEligibleColumn(string column)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var displayed = f.Pilot.Story;
        f.Pilot.Story = displayed with { Rev = displayed.Rev + 1, Column = column };

        var error = await Assert.ThrowsAsync<FlowException>(() =>
            f.Queue.Handle(f.Project, 10, displayed.Id, "app", default, expectedRevision: displayed.Rev));
        Assert.Contains("changed", error.Message);
        Assert.Empty(f.Runs.List());
        var fresh = await f.Queue.Handle(f.Project, 10, displayed.Id, "app", default, expectedRevision: f.Pilot.Story.Rev);
        Assert.Equal(column, fresh.Policy!.InitialColumn);
    }

    [Theory]
    [InlineData("Team Backlog")]
    [InlineData("Refinement")]
    [InlineData("Done")]
    public async Task QueueStory_ShouldRejectTicket_WhenColumnIsIneligible(string column)
    {
        using var f = new RunnerFixture();
        f.Pilot.Story = f.Pilot.Story with { Column = column, State = column == "Done" ? "Closed" : "Active" };
        var error = await Assert.ThrowsAsync<FlowException>(f.Add);
        Assert.Contains(column, error.Message);
        Assert.Empty(f.Runs.List());
        Assert.Equal(0, f.ModelReads);
        Assert.Equal(0, f.Turns);
    }

    [Theory]
    [InlineData("User Story", 10)]
    [InlineData("Bug", null)]
    public async Task QueueStory_ShouldVerifyTheBuildMove_WhenSelectedFromAnEarlierColumn(string type, int? parent)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        f.Pilot.Definition = Pilot.Board with
        {
            Columns = Pilot.Board.Columns.OrderBy(c => c.Name == "Refinement" ? 0 : 1)
                .Select(c => c with { BugState = c.Name == "Refinement" ? "New" : "Committed" }).ToArray()
        };
        f.Pilot.Story = f.Pilot.Story with
        {
            Type = type,
            Parent = parent,
            Column = "Refinement",
            State = type == "Bug" ? "New" : "Active"
        };
        f.Pilot.Ready();
        var feature = f.Pilot.Feature;

        var queued = await f.Queue.Handle(f.Project, parent, 11, "app", default, 1);

        Assert.Equal(("Build", 2, 1), (f.Pilot.Story.Column, f.Pilot.Story.Rev, f.Writes.Moves));
        Assert.Equal(type == "Bug" ? "Committed" : "Active", f.Pilot.Story.State);
        Assert.Equal("Refinement", queued.Policy!.InitialColumn);
        Assert.Equal(feature, f.Pilot.Feature);
        await Assert.ThrowsAsync<FlowException>(() => f.Queue.Handle(f.Project, parent, 11, "app", default, 2));
        Assert.Equal(1, f.Writes.Moves);
        Assert.Equal(0, f.Turns);
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("stale")]
    [InlineData("ignored")]
    [InlineData("new revision")]
    [InlineData("missing mapping")]
    [InlineData("new criteria")]
    public async Task QueueStory_ShouldNotDispatch_WhenBuildCannotBeConfirmed(string scenario)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        f.Pilot.Story = f.Pilot.Story with { Column = "Validate" };
        f.Writes.Deny = scenario == "denied";
        f.Writes.IgnoreMove = scenario == "ignored";
        if (scenario == "missing mapping")
        {
            f.Pilot.Definition = Pilot.Board with { Columns = Pilot.Board.Columns.Where(c => c.Name != "Build").ToArray() };
        }
        if (scenario == "new revision")
        {
            f.Writes.AfterWrite = () => f.Pilot.Story = f.Pilot.Story with { Rev = 3 };
        }
        if (scenario == "new criteria")
        {
            f.Writes.AfterWrite = () => f.Pilot.Story = f.Pilot.Story with { Criteria = "Different" };
        }

        var error = await Assert.ThrowsAsync<FlowException>(() =>
            f.Queue.Handle(f.Project, 10, 11, "app", default, scenario == "stale" ? 2 : 1));

        Assert.Empty(f.Runs.List());
        Assert.Equal(scenario == "denied", error.Denied);
        Assert.Equal(scenario is "denied" or "stale" or "missing mapping" ? 0 : 1, f.Writes.Moves);
        Assert.Equal(0, f.Turns);
    }

    [Fact]
    public async Task QueueStory_ShouldReadBackOnce_WhenAzureSavedBuildButTheResponseWasLost()
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        f.Pilot.Story = f.Pilot.Story with { Column = "Validate" };
        f.Writes.AfterWrite = () => throw new FlowException("Response lost.");

        var run = await f.Add();

        Assert.Equal(Stage.Queued, run.Stage);
        Assert.Equal(("Build", 1), (f.Pilot.Story.Column, f.Writes.Moves));
        Assert.Single(f.Runs.List());
    }

    [Fact]
    public async Task QueueStory_ShouldRejectChangedSelection_WhenSettingsResolutionTakesTime()
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        f.OnModelRead = () => f.Pilot.Story = f.Pilot.Story with { Rev = 2, Column = "Sign-off" };

        var error = await Assert.ThrowsAsync<FlowException>(() => f.Add(new("alpha", "high", Reviewer.AutoReview)));

        Assert.Contains("changed", error.Message);
        Assert.Empty(f.Runs.List());
    }

    [Theory]
    [InlineData("moved")]
    [InlineData("unavailable")]
    [InlineData("stale")]
    [InlineData("scope")]
    [InlineData("workflow")]
    public async Task Dispatch_ShouldStayIdle_WhenARecheckFails(string condition)
    {
        using var f = new RunnerFixture();
        var run = await f.Add();
        Change(f, condition);
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(Stage.Blocked, f.Runs.Get(run.Id).Stage);
        Assert.Equal(0, f.Connections);
        Assert.Equal(0, f.Created);
        await Assert.ThrowsAsync<FlowException>(f.Add);
        await Assert.ThrowsAsync<FlowException>(() => f.Controls.Resume(Pilot.Work, run.Id, default));
    }

    private static void Change(RunnerFixture f, string condition)
    {
        if (condition == "moved")
        {
            f.Pilot.Story = f.Pilot.Story with { Column = "Refinement" };
        }

        if (condition == "unavailable")
        {
            f.Pilot.Unavailable = true;
        }

        if (condition == "stale")
        {
            f.Pilot.Stale = true;
        }

        if (condition == "scope")
        {
            f.Pilot.Story = f.Pilot.Story with { Criteria = "Different work" };
        }

        if (condition == "workflow")
        {
            f.Pilot.WorkflowAvailable = false;
        }
    }

    [Fact]
    public async Task ControlRun_ShouldRetainTheHold_WhenTheDriverRestarts()
    {
        using var f = new RunnerFixture { Takeover = true };
        var run = await f.Add();
        await f.Driver.Handle(run.Id, default);
        var state = f.Runs.Get(run.Id);
        Assert.Equal(Hold.TakenOver, state.Hold);
        Assert.Equal(Interruption.Confirmed, state.Interruption);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(1, f.Turns);
        f.Takeover = false;
        await f.Controls.Resume(Pilot.Work, run.Id, default);
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(2, f.Turns);
        Assert.Equal(f.Original, f.ThreadIds.Last());
        Assert.Equal(1, f.Created);
        f.Controls.Suspend(run.Id, Hold.Stopped);
        f.Advance();
        await f.Watch.Poll(default);
        Assert.Equal(0, f.Reviews);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Equal(Hold.Stopped, f.Runs.Get(run.Id).Hold);
    }

    [Fact]
    public async Task Runner_ShouldKeepOneLeaseAndThread_WhenResuming()
    {
        using var f = new RunnerFixture();
        using var lease = f.Runs.RunnerLease();
        Assert.Throws<FlowException>(() => f.Runs.RunnerLease());
        var run = await f.Add();
        await f.Driver.Handle(run.Id, default);
        f.Controls.Open(run.Id);
        Assert.False(f.Runs.Get(run.Id).Held);
        f.Runs.Update(run.Id, r => r with { Stage = Stage.Driving, ActiveTurn = "turn-1", Dispatch = Guid.NewGuid() });
        f.WrongThread = true;
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(Stage.Blocked, f.Runs.Get(run.Id).Stage);
        Assert.Equal(1, f.Turns);
        Assert.Equal(f.Original, f.Runs.Get(run.Id).Thread);
    }
}
