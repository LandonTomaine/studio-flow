using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class ReviewerScopeTests
{
    private static async Task<Run> Stopped(RunnerFixture f)
    {
        f.PermissionInterrupted = true;
        var queued = await f.ExistingV1();
        await f.Driver.Handle(queued.Id, default);
        var stopped = f.Runs.Get(queued.Id);
        Assert.Equal(Stage.Blocked, stopped.Stage);
        Assert.Equal(f.Original, stopped.Thread);
        Assert.Equal(Reviewer.User, stopped.OriginalReviewer);
        Assert.Equal("turn-1", stopped.LastTurn);
        Assert.Null(stopped.Pr);
        Assert.True(stopped.PermissionStopped);
        f.PermissionInterrupted = false;
        f.Requests.Clear();
        return stopped;
    }

    private static async Task<(DriveRun Driver, Guid Id)> Select(RunnerFixture f)
    {
        var stopped = await Stopped(f);
        var driver = f.Driver;
        driver.SelectAutoReview(stopped);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Empty(f.Requests);
        await f.Controls.Resume(Pilot.Work, stopped.Id, default);
        return (driver, stopped.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewerScope_ShouldRestoreThePriorReviewer_WhenHandlingLaterFeedback(bool restart)
    {
        using var f = new RunnerFixture();
        var (driver, id) = await Select(f);
        f.Reply = (run, requested) =>
        {
            var saved = f.Runs.Get(id);
            var args = NativeReview.Arguments(saved, requested);
            Assert.Equal(f.Original.ToString("D"), args["threadId"]);
            if (requested.HasValue)
            {
                Assert.True(saved.ReviewerLocked);
                Assert.Equal(Reviewer.User, saved.Review?.Prior);
                Assert.Equal(f.Original, saved.Review?.Thread);
                Assert.Equal(requested == Reviewer.AutoReview ? "auto_review" : "user", args["approvalsReviewer"]);
            }
            else
            {
                Assert.DoesNotContain("approvalsReviewer", args);
            }

            return requested ?? f.CurrentReviewer;
        };
        f.OnTurn = run =>
        {
            Assert.True(run.ReviewerLocked);
            Assert.Equal(run.Review?.Dispatch, run.Dispatch);
            Assert.Throws<FlowException>(() => f.Controls.Open(id));
        };
        await driver.Handle(id, default);
        var delivered = f.Runs.Get(id);
        Assert.Equal(Stage.Watching, delivered.Stage);
        Assert.True(delivered.Review?.Restored);
        Assert.False(delivered.ReviewerLocked);
        Assert.Equal(Reviewer.User, f.CurrentReviewer);
        Assert.Equal([null, Reviewer.AutoReview, null, Reviewer.User, null], f.Requests);
        Assert.Equal(0, f.Opened);

        f.OnTurn = null;
        f.Page = new(true, [new("one", "Check the approved behavior")], f.Revision);
        f.Advance();
        await f.Watch.Poll(default);
        var follow = f.Runs.Get(id);
        Assert.Single(follow.Pending);
        Assert.Throws<FlowException>(() => f.Driver.SelectAutoReview(follow));
        await (restart ? f.Driver : driver).Handle(id, default);
        var done = f.Runs.Get(id);
        Assert.Equal([Reviewer.User, Reviewer.AutoReview, Reviewer.User], f.TurnReviewers);
        Assert.Equal([null, Reviewer.AutoReview, null, Reviewer.User, null, null], f.Requests);
        Assert.Equal(Stage.Watching, done.Stage);
        Assert.Single(done.Handled);
        Assert.Equal(delivered.Thread, done.Thread);
        Assert.Equal(delivered.Review, done.Review);
        Assert.Equal(delivered.Pr, done.Pr);
        Assert.Equal(1, f.Created);
        Assert.Single(f.ThreadIds, t => t is null);
        f.Controls.Open(id);
        Assert.Equal(1, f.Opened);
    }

    [Theory]
    [InlineData("reset")]
    [InlineData("readback")]
    [InlineData("unknown")]
    public async Task ReviewerScope_ShouldLockHandoffAndWork_WhenRestorationFails(string reason)
    {
        using var f = new RunnerFixture();
        var (driver, id) = await Select(f);
        f.Reply = (_, requested) =>
        {
            if (reason == "reset" && requested == Reviewer.User)
            {
                return Reviewer.AutoReview;
            }

            if (f.Requests.Count == 5)
            {
                return reason == "unknown" ? Reviewer.Unknown : Reviewer.AutoReview;
            }

            return requested ?? f.CurrentReviewer;
        };
        await driver.Handle(id, default);
        var blocked = f.Runs.Get(id);
        Assert.True(blocked.ReviewerLocked);
        Assert.Equal(Stage.Blocked, blocked.Stage);
        Assert.Null(blocked.Pr);
        Assert.Throws<FlowException>(() => f.Controls.Open(id));
        Assert.Throws<FlowException>(() => f.Driver.SelectAutoReview(blocked));
        await Assert.ThrowsAsync<FlowException>(() => f.Controls.Resume(Pilot.Work, id, default));
        f.Controls.Suspend(id, Hold.TakenOver);
        Assert.Equal(Hold.TakenOver, f.Runs.Get(id).Hold);
        Assert.Equal(0, f.Opened);
        f.Advance(10);
        await f.Watch.Poll(default);
        await f.Driver.Handle(id, default);
        Assert.Equal(0, f.Reviews);
        Assert.Equal(2, f.Turns);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));

        // Supported verification retries only the restoration. It cannot
        // consume the old opt-in, start work or open the desktop by itself.
        f.Reply = null;
        f.CurrentReviewer = Reviewer.User;
        f.Controls.CheckReviewer(id);
        Assert.Equal(id, DispatchPolicy.Next(f.Runs.List())?.Id);
        await f.Driver.Handle(id, default);
        var restored = f.Runs.Get(id);
        Assert.False(restored.ReviewerLocked);
        Assert.True(restored.Held);
        Assert.True(restored.Review?.Restored);
        Assert.Equal(Stage.Blocked, restored.Stage);
        Assert.Equal(2, f.Turns);
        Assert.Single(f.Requests, x => x == Reviewer.AutoReview);
        Assert.Equal(0, f.Opened);
        f.Controls.Open(id);
        Assert.Equal(1, f.Opened);
    }

    [Fact]
    public async Task ReviewerScope_ShouldLeaveHumanReviewIntact_WhenPreflightCannotVerifyTheSandbox()
    {
        using var fixture = new RunnerFixture();
        var (driver, id) = await Select(fixture);
        fixture.Sandbox = null;

        await driver.Handle(id, default);

        var stopped = fixture.Runs.Get(id);
        Assert.Equal((Stage.Blocked, Reviewer.User, false, 1),
            (stopped.Stage, fixture.CurrentReviewer, fixture.Requests.Any(request => request.HasValue), fixture.Turns));
    }

    [Fact]
    public async Task ReviewerScope_ShouldRecoverOnlyTheReviewer_WhenInterrupted()
    {
        using var f = new RunnerFixture();
        var (driver, id) = await Select(f);
        using var stop = new CancellationTokenSource();
        f.OnTurn = run =>
        {
            Assert.True(run.ReviewerLocked);
            stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => driver.Handle(id, stop.Token));
        var interrupted = f.Runs.Get(id);
        Assert.Equal(Reviewer.AutoReview, f.CurrentReviewer);
        Assert.Equal("turn-2", interrupted.ActiveTurn);
        Assert.False(interrupted.Review?.Restored);
        Assert.Throws<FlowException>(() => f.Controls.Open(id));
        f.OnTurn = null;
        await f.Driver.Handle(id, default);
        Assert.True(f.Runs.Get(id).UnconfirmedTurn);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        f.Controls.ConfirmStopped(id);
        await f.Driver.Handle(id, default);
        var restored = f.Runs.Get(id);
        Assert.True(restored.Held);
        Assert.True(restored.Review?.Restored);
        Assert.False(restored.ReviewerLocked);
        Assert.Equal(Reviewer.User, f.CurrentReviewer);
        Assert.Equal(f.Original, restored.Thread);
        Assert.Equal(2, f.Turns);
        Assert.Single(f.Requests, x => x == Reviewer.AutoReview);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Equal(0, f.Opened);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recovery_ShouldOnlyCheckTheOriginalTurn_WhenVerificationIsInterruptedAndTheMessageChanges(bool denied)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var run = await f.Add(new("alpha", "high", Reviewer.AutoReview));
        using var stop = new CancellationTokenSource();
        f.OnTurn = _ =>
        {
            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Driver.Handle(run.Id, stop.Token));
        Assert.False(f.Runs.Get(run.Id).CheckReviewer);

        f.OnTurn = null;
        f.Interrupted = true;
        using var restart = new CancellationTokenSource();
        f.Reply = (_, _) =>
        {
            restart.Cancel();
            throw new OperationCanceledException(restart.Token);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Driver.Handle(run.Id, restart.Token));

        f.Runs.Update(run.Id, current => current with { Message = "Different display wording." });
        var scheduled = Assert.Single(f.Runs.List());
        Assert.Equal(Stage.Blocked, scheduled.Stage);
        Assert.True(scheduled.CheckReviewer);
        Assert.Equal(run.Id, DispatchPolicy.Next([scheduled])?.Id);
        await Assert.ThrowsAsync<FlowException>(() => f.Controls.Resume(f.Project, run.Id, default));

        f.Reply = denied ? (_, _) => throw new FlowException("Access denied.", denied: true) : null;
        await f.Driver.Handle(run.Id, default);

        var result = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Blocked, result.Stage);
        Assert.False(result.CheckReviewer);
        Assert.Equal(denied, result.ReviewerLocked);
        Assert.Equal(denied, result.HoldsSlot);
        Assert.Equal(denied ? Reviewer.AutoReview : Reviewer.User, f.CurrentReviewer);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        var next = run with { Id = Guid.NewGuid(), Story = 12 };
        Assert.Equal(denied ? null : next.Id, DispatchPolicy.Next([result, next])?.Id);

        if (denied)
        {
            Assert.Equal(Blocker.Access, result.Blocker);
            f.Reply = null;
            var before = f.Connections;
            await f.Driver.Handle(run.Id, default);
            Assert.Equal(before, f.Connections);
            f.Controls.CheckReviewer(run.Id);
            await f.Driver.Handle(run.Id, default);
            Assert.False(f.Runs.Get(run.Id).HoldsSlot);
        }
        Assert.Equal(1, f.Turns);
    }

    private const string LegacyCheck = "Confirm the prior runner turn has stopped before checking the reviewer.";

    private static async Task<Run> SaveInterruptedRun(RunnerFixture f, string? message, Blocker? blocker = null)
    {
        var queued = await f.Add(new("alpha", "high", Reviewer.AutoReview));
        var dispatch = Guid.NewGuid();
        return f.Runs.Update(queued.Id, run => run with
        {
            Thread = f.Original,
            Stage = Stage.Blocked,
            ActiveTurn = "turn-1",
            Dispatch = dispatch,
            OriginalReviewer = Reviewer.User,
            Review = new(f.Original, dispatch, Reviewer.User, false),
            Blocker = blocker,
            Message = message
        });
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("Confirm the prior runner turn has stopped before checking the reviewer", null)]
    [InlineData("The previous turn could not be verified.", null)]
    [InlineData(LegacyCheck, Blocker.Access)]
    public async Task Recovery_ShouldStayBlocked_WhenTheLegacyRequestIsMissingOrDenied(string? message, Blocker? blocker)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var run = await SaveInterruptedRun(f, message, blocker);

        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(0, f.Connections);
        Assert.True(f.Runs.Get(run.Id).HoldsSlot);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Recovery_ShouldRestoreTheReviewerWithoutStartingATurn_WhenTheOriginalTurnIsConfirmedStopped(
        bool busy, bool foreign)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var saved = await SaveInterruptedRun(f, LegacyCheck);
        Assert.Equal(saved.Id, DispatchPolicy.Next(f.Runs.List())?.Id);
        f.Runs.Update(saved.Id, run => run with { Message = "Checking the previous turn." });
        f.CurrentReviewer = Reviewer.AutoReview;
        f.Interrupted = true;
        f.StillRunning = busy;
        f.ForeignTurn = foreign;

        Assert.Equal(saved.Id, DispatchPolicy.Next(f.Runs.List())?.Id);
        await f.Driver.Handle(saved.Id, default);

        var result = f.Runs.Get(saved.Id);
        Assert.Equal(Stage.Blocked, result.Stage);
        Assert.Equal(Hold.None, result.Hold);
        Assert.Equal(0, f.Turns);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        if (busy || foreign)
        {
            Assert.True(result.ReviewerLocked);
            Assert.Equal("turn-1", result.ActiveTurn);
            Assert.All(f.Requests, request => Assert.Null(request));
            Assert.Equal("Run interrupted", result.Status);
        }
        else
        {
            Assert.False(result.ReviewerLocked);
            Assert.False(result.UnconfirmedTurn);
            Assert.Equal("turn-1", result.LastTurn);
            Assert.Equal(Reviewer.User, f.CurrentReviewer);
        }
    }

    [Fact]
    public async Task ReviewerScope_ShouldDeferOpening_WhenTakeoverRequiresRestoration()
    {
        using var f = new RunnerFixture();
        var (driver, id) = await Select(f);
        f.Takeover = true;
        await driver.Handle(id, default);
        var held = f.Runs.Get(id);
        Assert.Equal(Hold.TakenOver, held.Hold);
        Assert.Equal(Interruption.Confirmed, held.Interruption);
        Assert.True(held.Review?.Restored);
        Assert.Equal(Reviewer.User, f.CurrentReviewer);
        Assert.Equal(0, f.Opened);
        f.Controls.Open(id);
        Assert.Equal(1, f.Opened);
    }

    [Theory]
    [InlineData(Reviewer.Unknown)]
    [InlineData(Reviewer.AutoReview)]
    public async Task ReviewerScope_ShouldRequireTheOriginalUser_WhenReadingInitialState(Reviewer current)
    {
        using var f = new RunnerFixture();
        var (driver, id) = await Select(f);
        f.CurrentReviewer = current;
        await driver.Handle(id, default);
        var blocked = f.Runs.Get(id);
        Assert.True(blocked.ReviewerLocked);
        Assert.Null(blocked.Review);
        Assert.Equal(Stage.Blocked, blocked.Stage);
        Assert.Equal(1, f.Turns);
        Assert.Null(Assert.Single(f.Requests));
        Assert.Throws<FlowException>(() => f.Controls.Open(id));
        await Assert.ThrowsAsync<FlowException>(() => f.Controls.Resume(Pilot.Work, id, default));
    }

    [Theory]
    [InlineData(Reviewer.User, true)]
    [InlineData(Reviewer.Unknown, false)]
    [InlineData(Reviewer.AutoReview, false)]
    public async Task ReviewerScope_ShouldVerifyIndependently_WhenResumingAnOlderRun(Reviewer actual, bool allowed)
    {
        using var f = new RunnerFixture { Turns = 1, CurrentReviewer = actual };
        var queued = await f.ExistingV1();
        var legacy = f.Runs.Update(queued.Id, r => r with
        {
            Stage = Stage.Blocked,
            Thread = f.Original,
            ModelTurns = 1,
            LastTurn = "turn-1",
            NativeControls = "User · on request · read-only · network off",
            BaseRevision = f.Revision,
            Head = f.Revision
        });
        f.Evidence = new(true, f.Revision, null, false, null, false);
        var driver = f.Driver;
        Assert.Equal(Reviewer.Unknown, legacy.OriginalReviewer);
        driver.SelectAutoReview(legacy);
        await f.Controls.Resume(Pilot.Work, legacy.Id, default);
        await driver.Handle(legacy.Id, default);
        var result = f.Runs.Get(legacy.Id);
        Assert.Null(f.Requests[0]);
        Assert.Equal(allowed ? 1 : 0, f.Requests.Count(x => x == Reviewer.AutoReview));
        Assert.Equal(allowed ? 2 : 1, f.Turns);
        Assert.Equal(allowed ? Stage.Watching : Stage.Blocked, result.Stage);
        Assert.Equal(!allowed, result.ReviewerLocked);
        Assert.Equal(legacy.Thread, result.Thread);
        Assert.Equal(0, f.Created);
        Assert.All(f.ThreadIds, t => Assert.Equal(f.Original, t));
    }

    [Fact]
    public async Task ReviewerScope_ShouldRejectStickyReview_WhenLaterFeedbackArrives()
    {
        using var f = new RunnerFixture();
        var (driver, id) = await Select(f);
        await driver.Handle(id, default);
        f.CurrentReviewer = Reviewer.AutoReview;
        f.Page = new(true, [new("new", "Check the criteria")], f.Revision);
        f.Advance();
        await f.Watch.Poll(default);
        await f.Driver.Handle(id, default);
        var blocked = f.Runs.Get(id);
        Assert.True(blocked.Review?.Restored);
        Assert.True(blocked.ReviewerMismatch);
        Assert.Equal(Stage.Blocked, blocked.Stage);
        Assert.Single(blocked.Pending);
        Assert.Empty(blocked.Handled);
        Assert.Equal(2, f.Turns);
        Assert.Throws<FlowException>(() => f.Controls.Open(id));
        Assert.Null(f.Requests.Last());
        f.Controls.CheckReviewer(id);
        await f.Driver.Handle(id, default);
        Assert.True(f.Runs.Get(id).ReviewerLocked);
        Assert.Equal(Reviewer.AutoReview, f.CurrentReviewer);
        Assert.Single(f.Requests, x => x == Reviewer.User);
        Assert.Single(f.Requests, x => x == Reviewer.AutoReview);
        Assert.Equal(2, f.Turns);
    }

    [Fact]
    public async Task ReviewerScope_ShouldAvoidReset_WhenTheConversationChangedOrIsBusy()
    {
        using var f = new RunnerFixture();
        var (driver, id) = await Select(f);
        f.OnTurn = _ => f.ForeignTurn = true;
        await driver.Handle(id, default);
        var blocked = f.Runs.Get(id);
        Assert.True(blocked.ReviewerLocked);
        Assert.Equal(Stage.Blocked, blocked.Stage);
        Assert.DoesNotContain(Reviewer.User, f.Requests);
        f.ForeignTurn = false;
        f.StillRunning = true;
        f.Controls.CheckReviewer(id);
        await f.Driver.Handle(id, default);
        Assert.True(f.Runs.Get(id).ReviewerLocked);
        Assert.DoesNotContain(Reviewer.User, f.Requests);
        Assert.False(f.Interrupted);
        Assert.Equal(0, f.Opened);
        Assert.Equal(2, f.Turns);
    }

    [Fact]
    public async Task ReviewerScope_ShouldVerifyWithoutReset_WhenTheOverrideAlreadyDropped()
    {
        using var f = new RunnerFixture();
        var (driver, id) = await Select(f);
        f.OnTurn = _ => f.CurrentReviewer = Reviewer.User;
        await driver.Handle(id, default);
        var result = f.Runs.Get(id);
        Assert.True(result.Review?.Restored);
        Assert.Equal(Stage.Watching, result.Stage);
        Assert.Equal([null, Reviewer.AutoReview, null, null], f.Requests);
    }

    [Fact]
    public async Task ReviewerScope_ShouldConsumeTheOptIn_WhenARequestIsDeclined()
    {
        using var f = new RunnerFixture();
        var (driver, id) = await Select(f);
        f.Denied = true;
        await driver.Handle(id, default);
        var denied = f.Runs.Get(id);
        Assert.True(denied.PermissionStopped);
        Assert.True(denied.Review?.Restored);
        Assert.Equal(Reviewer.User, f.CurrentReviewer);
        Assert.Equal(Stage.Blocked, denied.Stage);
        Assert.Throws<FlowException>(() => f.Driver.SelectAutoReview(denied));
        await driver.Handle(id, default);
        Assert.Equal(2, f.Turns);
        Assert.Single(f.Requests, x => x == Reviewer.AutoReview);
    }
}
