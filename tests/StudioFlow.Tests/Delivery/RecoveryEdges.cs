using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class RecoveryEdges
{
    [Fact]
    public async Task Recovery_ShouldVerifyOnly_WhenManualDeliveryAlreadyPublished()
    {
        using var f = new RunnerFixture { Takeover = true };
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        f.Takeover = false;
        f.Evidence = new(true, f.Revision, f.Revision, false,
            new("reader", 123, "Filter", "active", "https://dev.azure.com/example/pr/123", f.Revision), true);
        await f.Controls.Resume(Pilot.Work, run.Id, default);
        await f.Driver.Handle(run.Id, default);
        var resumed = f.Runs.Get(run.Id);
        Assert.Contains("Verify this handoff without repeating delivery", f.LastAssignment);
        Assert.DoesNotContain("Push only", f.LastAssignment);
        Assert.Contains("Verify only.", f.LastAssignment);
        Assert.Contains("No edits, pushes, PRs, comments, or remote queries.", f.LastAssignment);
        Assert.DoesNotContain("authorizes Codex", f.LastAssignment);
        Assert.DoesNotContain("Edit, test", f.LastAssignment);
        Assert.DoesNotContain("open one PR", f.LastAssignment);
        Assert.Contains("node --test alone", f.LastAssignment);
        Assert.Equal(f.Original, resumed.Thread);
        Assert.Equal(Stage.Watching, resumed.Stage);
        Assert.True(resumed.TestedHead);
        Assert.Equal(123, resumed.Pr?.Number);
        Assert.Equal(1, f.Created);

        f.Page = new(true, [new("a", "Confirm matching is literal")], f.Revision);
        f.Advance();
        await f.Watch.Poll(default);
        await f.Driver.Handle(run.Id, default);
        Assert.Contains("Keep the existing branch and PR", f.LastAssignment);
        Assert.DoesNotContain("Verify only.", f.LastAssignment);
        Assert.Contains("only changed or missing", f.LastAssignment);
        Assert.DoesNotContain("otherwise open one", f.LastAssignment);
        Assert.Single(f.Runs.Get(run.Id).Handled);
        Assert.Equal(f.Original, f.Runs.Get(run.Id).Thread);
    }

    [Fact]
    public async Task Connection_ShouldReuseWorktree_WhenManuallyRetryingInitialization()
    {
        using var f = new RunnerFixture { InitializeFailed = true };
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        var blocked = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Blocked, blocked.Stage);
        Assert.False(blocked.ThreadUncertain);
        Assert.Null(blocked.Thread);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        f.InitializeFailed = false;
        await f.Controls.Resume(Pilot.Work, run.Id, default);
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(1, f.Created);
        Assert.Equal(1, f.Turns);
        Assert.Equal(f.Original, f.Runs.Get(run.Id).Thread);
    }

    [Fact]
    public async Task Connection_ShouldAvoidAnotherThread_WhenStartupIsUncertain()
    {
        using var f = new RunnerFixture { StartUncertain = true };
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        var blocked = f.Runs.Get(run.Id);
        Assert.True(blocked.ThreadUncertain);
        Assert.Null(blocked.Thread);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        f.StartUncertain = false;
        await Assert.ThrowsAsync<FlowException>(() => f.Controls.Resume(Pilot.Work, run.Id, default));
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(1, f.Connections);
        Assert.Equal(0, f.Turns);
    }

    [Fact]
    public async Task Review_ShouldWaitFiveMinutes_WhenTheResponseIsMalformed()
    {
        using var f = new RunnerFixture();
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        f.Page = new(true, [], f.Revision);
        f.Advance();
        await f.Watch.Poll(default);
        var last = f.Runs.Get(run.Id).LastPoll;
        f.ReviewMalformed = true;
        f.Advance();
        await f.Watch.Poll(default);
        var stale = f.Runs.Get(run.Id);
        Assert.Equal(last, stale.LastPoll);
        Assert.NotNull(stale.PollError);
        Assert.DoesNotContain("private", stale.PollError);
        Assert.Equal("Review check stale", stale.Status);
        f.ReviewMalformed = false;
        f.Advance(4);
        await f.Watch.Poll(default);
        Assert.Equal(2, f.Reviews);
        f.Advance(1);
        await f.Watch.Poll(default);
        Assert.Null(f.Runs.Get(run.Id).PollError);
        Assert.Equal(3, f.Reviews);
        Assert.Equal(1, f.Turns);
    }

    [Fact]
    public async Task Review_ShouldRejectAnUnpolledRevision_WhenRemoteAndApiBothAdvance()
    {
        using var f = new RunnerFixture();
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        f.Page = new(true, [new("comment", "Verify punctuation")], f.Revision);
        f.Advance();
        await f.Watch.Poll(default);
        var next = new string('c', 40);
        f.Page = f.Page with { Revision = next };
        f.Evidence = f.Evidence with { Head = next, RemoteHead = next, Pr = f.Evidence.Pr! with { Revision = next } };
        await f.Driver.Handle(run.Id, default);
        var blocked = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Blocked, blocked.Stage);
        Assert.Single(blocked.Pending);
        Assert.False(blocked.TestedHead);
        Assert.Equal(next, blocked.Pr?.Revision);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(1, f.Turns);
        Assert.Equal(1, f.Connections);
    }

    [Theory]
    [InlineData(false, Stage.Watching)]
    [InlineData(true, Stage.Blocked)]
    public async Task Feedback_ShouldAvoidExecution_WhenTheCommentIsDeleted(bool dirty, Stage expected)
    {
        using var f = new RunnerFixture();
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        f.Page = new(true, [new("comment", "Check order")], f.Revision);
        f.Advance();
        await f.Watch.Poll(default);
        f.Evidence = f.Evidence with { Dirty = dirty };
        f.Page = new(true, [], f.Revision);
        await f.Driver.Handle(run.Id, default);
        var outcome = f.Runs.Get(run.Id);
        Assert.Equal(expected, outcome.Stage);
        Assert.Empty(outcome.Handled);
        Assert.Equal(1, f.Turns);
        Assert.Equal(1, f.Connections);
    }

    [Fact]
    public async Task Recovery_ShouldPreserveTurnIdentity_WhenFeedbackDisappears()
    {
        using var f = new RunnerFixture();
        var request = await f.ExistingV1();
        await f.Driver.Handle(request.Id, default);
        f.Page = new(true, [new("comment", "Check order")], f.Revision);
        f.Advance();
        await f.Watch.Poll(default);
        var dispatch = Guid.NewGuid();
        f.Runs.Update(request.Id, r => r with { Stage = Stage.Driving, ActiveTurn = "turn-2", Dispatch = dispatch });
        f.Page = new(true, [], f.Revision);
        await f.Driver.Handle(request.Id, default);
        var outcome = f.Runs.Get(request.Id);
        Assert.True(outcome.UnconfirmedTurn);
        Assert.Equal(dispatch, outcome.Dispatch);
        Assert.Equal("turn-2", outcome.ActiveTurn);
        Assert.Empty(outcome.Handled);
        Assert.Single(outcome.Pending);
        Assert.Equal(1, f.Turns);
    }

    [Fact]
    public async Task Feedback_ShouldStopBeforeDispatch_WhenThePrChanges()
    {
        using var f = new RunnerFixture();
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        f.Page = new(true, [new("feedback", "Add another check")], f.Revision);
        f.Advance();
        await f.Watch.Poll(default);
        f.Page = f.Page with { Revision = new string('d', 40) };
        await f.Driver.Handle(run.Id, default);
        var blocked = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Blocked, blocked.Stage);
        Assert.Empty(blocked.Handled);
        Assert.Equal(1, f.Turns);
        Assert.Equal(1, f.Connections);
    }
}
