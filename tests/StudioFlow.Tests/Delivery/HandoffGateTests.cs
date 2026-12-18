using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Features;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class HandoffGateTests
{
    private static async Task<Guid> Watching(RunnerFixture f)
    {
        var run = await f.Add();
        await f.Deliver(run.Id);
        Assert.Equal(Stage.Watching, f.Runs.Get(run.Id).Stage);
        return run.Id;
    }

    private static async Task Check(RunnerFixture f)
    {
        f.Advance();
        await f.Watch.Poll(default);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("missing")]
    [InlineData("stale")]
    [InlineData("malformed")]
    [InlineData("review")]
    [InlineData("evidence")]
    [InlineData("link")]
    [InlineData("other-source")]
    [InlineData("other-definition")]
    public async Task Handoff_ShouldWaitOutsideTheSlot_WhenEvidenceIsIncomplete(string gap)
    {
        using var f = new RunnerFixture();
        var id = await Watching(f);
        f.ReviewMalformed = gap == "malformed";
        f.Page = f.Current(gap switch
        {
            "pending" => CheckState.Pending,
            "missing" => CheckState.Missing,
            "stale" => CheckState.Stale,
            _ => CheckState.Passed
        }, reviewed: gap != "review", linked: gap != "link", demo: gap == "evidence" ? null : "https://example.org/video");
        if (gap is "other-source" or "other-definition")
        {
            var build = f.Page.Checks!.Builds[0];
            f.Page.Checks.Builds[0] = gap == "other-source" ? build with { Revision = "old" } : build with { Definition = 99 };
        }
        await Check(f);
        await Check(f);
        var waiting = f.Runs.Get(id);
        Assert.Equal(Stage.Watching, waiting.Stage);
        Assert.False(waiting.VerifiedHandoff);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Equal(2, f.Turns);
        Assert.Equal(0, f.Writes.Moves);
        Assert.Empty(f.Writes.Comments);
        Assert.Equal("Build", f.Pilot.Story.Column);
        f.ReviewMalformed = false;
        f.Page = f.Current();
        await Check(f);
        var handoff = f.Runs.Get(id);
        Assert.True(handoff.VerifiedHandoff, handoff.Message ?? handoff.PollError);
        Assert.Equal(f.Revision, handoff.Handoff!.Revision);
        Assert.Equal("Validate", f.Pilot.Story.Column);
        Assert.Equal("Active", f.Pilot.Story.State);
        await Check(f);
        Assert.Equal(1, f.Writes.Moves);
        Assert.Equal(2, f.Turns);
        Assert.Empty(f.Writes.Comments);
    }

    [Fact]
    public async Task Handoff_ShouldPreserveLaterDecisions_WhenTheTeamMovesAVerifiedStory()
    {
        using var f = new RunnerFixture();
        var id = await Watching(f);
        f.Page = f.Current();
        await Check(f);
        Assert.True(f.Runs.Get(id).VerifiedHandoff);
        f.Pilot.Story = f.Pilot.Story with { Column = "Sign Off", Rev = 3 };
        await Check(f);
        Assert.Equal("Sign Off", f.Runs.Get(id).Handoff!.Column);
        f.Pilot.Story = f.Pilot.Story with { Column = "Build", Rev = 4 };
        await Check(f);
        await Check(f);
        Assert.False(f.Runs.Get(id).VerifiedHandoff);
        Assert.Equal("Build", f.Pilot.Story.Column);
        Assert.Equal(1, f.Writes.Moves);
        Assert.Equal(2, f.Turns);
    }

    [Fact]
    public async Task Handoff_ShouldReadBackWithoutResuming_WhenPausedDuringAWrite()
    {
        using var f = new RunnerFixture();
        var id = await Watching(f);
        f.Page = f.Current();
        f.Writes.AfterWrite = () => f.Controls.Suspend(id, Hold.Paused);
        await Check(f);
        Assert.NotNull(f.Runs.Get(id).Intent);
        await f.Watch.Recover(default);
        Assert.NotNull(f.Runs.Get(id).Intent);
        await f.Watch.CheckUpdate(id, default);
        var held = f.Runs.Get(id);
        Assert.Equal(Hold.Paused, held.Hold);
        Assert.Null(held.Intent);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Equal("Validate", held.Handoff!.Column);
        Assert.Equal(1, f.Writes.Moves);
        Assert.Equal(2, f.Turns);
    }

    [Theory]
    [InlineData("Validate")]
    [InlineData("Sign Off")]
    [InlineData("Done")]
    public async Task Handoff_ShouldRespectManualMoves_WhenTheStoryLeavesBuild(string column)
    {
        using var f = new RunnerFixture();
        var id = await Watching(f);
        f.Page = f.Current();
        f.Pilot.Story = f.Pilot.Story with { Column = column, Rev = 2 };
        await Check(f);
        Assert.Equal(column, f.Pilot.Story.Column);
        Assert.Equal(0, f.Writes.Moves);
        Assert.Equal(column != "Done", f.Runs.Get(id).VerifiedHandoff);
    }

    [Theory]
    [InlineData("concurrent")]
    [InlineData("ignored")]
    [InlineData("denied")]
    [InlineData("manual-hold")]
    [InlineData("recheck")]
    public async Task Handoff_ShouldRequireColumnReadback_WhenTheStoryChangesDuringUpdate(string issue)
    {
        using var f = new RunnerFixture();
        var id = await Watching(f);
        f.Page = f.Current();
        f.Writes.Deny = issue == "denied";
        f.Writes.IgnoreMove = issue == "ignored";
        if (issue == "concurrent")
        {
            f.Writes.BeforeWrite = () =>
            f.Pilot.Story = f.Pilot.Story with { Column = "Sign Off", Rev = 2 };
        }

        f.BeforeReview = n =>
        {
            if (n != 2)
            {
                return;
            }

            if (issue == "manual-hold")
            {
                f.Controls.Suspend(id, Hold.Paused);
            }

            if (issue == "recheck")
            {
                f.Page = f.Current(CheckState.Pending);
            }
        };
        await Check(f);
        await Check(f);
        Assert.False(f.Runs.Get(id).VerifiedHandoff);
        Assert.Equal(issue == "concurrent" ? "Sign Off" : "Build", f.Pilot.Story.Column);
        Assert.Equal(issue == "ignored" ? 1 : 0, f.Writes.Moves);
        Assert.Equal(2, f.Turns);
        if (issue == "ignored")
        {
            Assert.NotNull(f.Runs.Get(id).Intent);
            await f.Watch.Recover(default);
            Assert.Equal(1, f.Writes.Moves);
            Assert.Equal(Stage.Blocked, f.Runs.Get(id).Stage);
        }
    }

    [Fact]
    public async Task Review_ShouldReuseTheOriginalThread_WhenFailureAttemptOrCommentChanges()
    {
        using var f = new RunnerFixture();
        var id = await Watching(f);
        f.Page = f.Current(CheckState.Failed);
        f.Advance(4);
        await f.Watch.Poll(default);
        Assert.Equal(0, f.Reviews);
        f.Advance(1);
        await f.Watch.Poll(default);
        var failed = f.Runs.Get(id);
        Assert.Equal(Stage.Queued, failed.Stage);
        Assert.Equal($"ci/{f.Revision}/42/95/1", Assert.Single(failed.Pending));
        await f.Deliver(id);
        Assert.Contains("PR build 95", f.LastAssignment);
        await Check(f);
        Assert.Equal(3, f.Turns);
        Assert.Equal(Stage.Watching, f.Runs.Get(id).Stage);
        Assert.Equal(0, f.Writes.Moves);
        f.Page = f.Current(CheckState.Failed, attempt: 2, comments: [new("7/1/v1", "Check long titles")]);
        await Check(f);
        Assert.Equal(2, f.Runs.Get(id).Pending.Length);
        await f.Deliver(id);
        await Check(f);
        Assert.Equal(4, f.Turns);
        f.Page = f.Current(CheckState.Pending, comments: [new("7/1/v2", "Check long titles at 200%")]);
        await Check(f);
        f.OnTurn = _ => f.Revision = new string('c', 40);
        await f.Deliver(id);
        var fixedRun = f.Runs.Get(id);
        Assert.Equal(6, f.Turns);
        Assert.Equal(f.Original, fixedRun.Thread);
        Assert.Single(f.ThreadIds, t => t is null);
        Assert.Equal(failed.Branch, fixedRun.Branch);
        Assert.Equal(failed.Pr!.Number, fixedRun.Pr!.Number);
        Assert.Equal(f.Revision, fixedRun.Tested!.Revision);
        Assert.Null(fixedRun.Checks);
        Assert.Equal(4, fixedRun.Handled.Length);
        f.Page = f.Current(CheckState.Pending);
        await Check(f);
        Assert.False(f.Runs.Get(id).VerifiedHandoff);
        f.Page = f.Current();
        await Check(f);
        Assert.True(f.Runs.Get(id).VerifiedHandoff);
        Assert.Equal(1, f.Writes.Moves);
        Assert.Empty(f.Writes.Comments);
    }

    [Fact]
    public async Task Review_ShouldRequireEveryConfiguredCheck_WhenOneBuildCannotComplete()
    {
        using var f = new RunnerFixture();
        var map = f.Project.Map;
        f.Project = f.Project with { Map = map with { Targets = [map.Targets[0] with { Delivery = new("42,43") }] } };
        var id = await Watching(f);
        f.Page = f.Current();
        f.Page.Checks!.Builds[1] = f.Page.Checks.Builds[1] with { Build = 96, State = CheckState.Pending };
        await Check(f);
        Assert.False(f.Runs.Get(id).ReadyForHandoff);
        Assert.Equal(0, f.Writes.Moves);
        f.Page = f.Current(CheckState.Failed);
        await Check(f);
        Assert.Equal(2, f.Runs.Get(id).Pending.Length);
        f.Page = f.Current(CheckState.Blocked);
        await f.Driver.Handle(id, default);
        await Check(f);
        await Check(f);
        Assert.Equal(Blocker.Pipeline, f.Runs.Get(id).Blocker);
        Assert.Single(f.Writes.Comments);
        Assert.Equal(0, f.Writes.Moves);
        Assert.Equal(2, f.Turns);
    }

    [Fact]
    public async Task Review_ShouldAvoidModelCalls_WhenACheckResolvesBeforeDispatch()
    {
        using var f = new RunnerFixture();
        var id = await Watching(f);
        f.Page = f.Current(CheckState.Failed);
        await Check(f);
        f.Page = f.Current(CheckState.Pending);
        await f.Driver.Handle(id, default);
        Assert.Equal(Stage.Watching, f.Runs.Get(id).Stage);
        Assert.Equal(2, f.Turns);
        Assert.Empty(f.Runs.Get(id).Pending);
        f.Page = f.Current() with { Active = false };
        await Check(f);
        var reads = f.Reviews;
        await Check(f);
        Assert.Equal(reads, f.Reviews);
        Assert.Equal(Stage.Closed, f.Runs.Get(id).Stage);
        Assert.Equal(0, f.Writes.Moves);
    }

    [Theory]
    [InlineData(BoardAction.Advance)]
    [InlineData(BoardAction.Comment)]
    public async Task BoardUpdates_ShouldRejectStaleRequests_WhenPublicationAccessWasDenied(BoardAction action)
    {
        using var f = new RunnerFixture();
        var id = await Watching(f);
        f.Page = f.Current();
        var snapshot = f.Runs.Update(id, r => action == BoardAction.Advance
            ? r with { Checks = f.Page.Checks }
            : r with { Stage = Stage.Blocked, Blocker = Blocker.Publication });
        Assert.Equal(action == BoardAction.Advance, snapshot.ReadyForHandoff);
        var denied = f.Runs.Update(id, r => r with { Publication = r.Publication! with { Claimed = true, AccessDenied = true } });
        Assert.False(denied.ReadyForHandoff);
        if (action == BoardAction.Advance)
        {
            await f.Board.Advance(f.Project, snapshot, default);
        }
        else
        {
            await f.Board.Report(snapshot, default);
        }

        Assert.Null(f.Runs.Get(id).Intent);
        Assert.Empty(f.Writes.Comments);
        Assert.Equal(0, f.Writes.Moves);
        Assert.Equal("Build", f.Pilot.Story.Column);
    }

    [Fact]
    public async Task Blocker_ShouldPostOneSafeAction_WhenAccessIsDenied()
    {
        using var f = new RunnerFixture();
        var id = await Watching(f);
        f.ReviewDenied = true;
        await Check(f);
        await Check(f);
        await f.Watch.Recover(default);
        await Check(f);
        Assert.Equal(1, f.Reviews);
        Assert.Equal(2, f.Turns);
        var held = f.Runs.Get(id);
        Assert.Equal(Stage.Blocked, held.Stage);
        Assert.Equal("Build", f.Pilot.Story.Column);
        Assert.Equal(0, f.Writes.Moves);
        var comment = Assert.Single(f.Writes.Comments);
        Assert.DoesNotContain("PR read denied.", comment.Message);
        Assert.Contains("restore", comment.Message);
        Assert.Contains(id.ToString("N"), comment.Marker);
        Assert.Equal(held.Pr!.Url, comment.Link);
    }

    [Fact]
    public async Task BoardUpdates_ShouldStayDisabled_WhenRecoveringAnOlderTicket()
    {
        using var f = new RunnerFixture();
        var run = await f.ExistingV1();
        await f.Deliver(run.Id);
        f.Page = f.Current();
        await Check(f);
        f.ReviewDenied = true;
        await Check(f);
        Assert.Equal(0, f.Writes.Moves);
        Assert.Empty(f.Writes.Comments);
        Assert.False(f.Runs.Get(run.Id).VerifiedHandoff);
        Assert.Throws<StudioFlow.Application.Projects.FlowException>(() =>
            f.Runs.Update(run.Id, r => r with { Schema = 2, Policy = new(new("42"), Pilot.Scope, Pilot.Board.Id, Pilot.Board.Field, "Build") }));
    }
}
