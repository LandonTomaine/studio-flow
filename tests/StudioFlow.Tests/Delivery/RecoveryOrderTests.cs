using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class RecoveryOrderTests
{
    private sealed class Crash : Exception;

    private static async Task LosePublicationReceipt(RunnerFixture f, Guid id)
    {
        await f.Driver.Handle(id, default);
        using var crash = new CancellationTokenSource();
        f.AfterRemotePublication = r =>
        {
            Assert.Equal(Purpose.Publish, r.Purpose);
            f.ServerCompletedTurn = r.ActiveTurn;
            crash.Cancel(); // A process exit cannot run reviewer cleanup.
            throw new Crash();
        };
        await Assert.ThrowsAsync<Crash>(() => f.Driver.Handle(id, crash.Token));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Recovery_ShouldReclaimABeforeBAndC_WhenPublicationOutlivesTheRunner(bool autoReview, bool loseConfirmation)
    {
        using var a = new RunnerFixture();
        using var b = new RunnerFixture(a.Folder);
        using var c = new RunnerFixture(a.Folder);
        // Independent fake native sessions and Azure stories share the real
        // run store and single-slot lease. All queue timestamps are identical.
        foreach (var (fixture, id) in new[] { (b, 12), (c, 13) })
        {
            fixture.Pilot.Now = a.GetUtcNow();
            fixture.Pilot.Story = fixture.Pilot.Story with { Id = id };
            fixture.Pilot.Ready();
        }
        var first = await a.Add(autoReview ? new(null, null, Reviewer.AutoReview) : null);
        var second = await b.Add();
        var third = await c.Add();
        Assert.Equal(first.Created, third.Created);
        Assert.True(first.Sequence < second.Sequence && second.Sequence < third.Sequence);
        Run Next() => DispatchPolicy.Next(a.Runs.List().Reverse().ToArray())!;
        using (a.Runs.RunnerLease())
        {
            Assert.Equal(first.Id, Next().Id);
            await LosePublicationReceipt(a, first.Id);
        }
        var lost = a.Runs.Get(first.Id);
        Assert.Null(lost.Pr);
        Assert.Equal(a.Revision, lost.Tested?.Revision);
        Assert.Equal(a.Original, lost.Thread);
        Assert.Equal(123, a.Evidence.Pr?.Number);
        int connections = a.Requests.Count;
        if (autoReview)
        {
            Assert.Equal(Reviewer.AutoReview, a.CurrentReviewer);
            Assert.Equal(Reviewer.User, lost.OriginalReviewer);
            Assert.NotNull(lost.Dispatch);
            Assert.Equal(lost.Dispatch, lost.Review?.Dispatch);
            Assert.Equal(lost.Dispatch, lost.Publication?.Dispatch);
            Assert.False(lost.Review!.Restored);
        }
        using var lease = a.Runs.RunnerLease();
        await a.Watch.Recover(default);
        Assert.Equal(first.Id, Next().Id);
        if (loseConfirmation)
        {
            a.Reply = (_, requested) => requested ?? Reviewer.AutoReview;
        }

        await a.Driver.Handle(first.Id, default);
        if (loseConfirmation)
        {
            var failed = a.Runs.Get(first.Id);
            Assert.True(failed.ReviewerLocked);
            Assert.Null(failed.Dispatch);
            Assert.Null(failed.ActiveTurn);
            Assert.Null(failed.Pr);
            Assert.Equal(Stage.Blocked, failed.Stage);
            a.Advance(60);
            await a.Watch.Recover(default);
            Assert.Null(DispatchPolicy.Next(a.Runs.List()));
            Assert.Equal(0, b.Turns + c.Turns);
            Assert.Equal([null, null, Reviewer.User, null], a.Requests.Skip(connections));
            a.Reply = null;
            a.Controls.CheckReviewer(first.Id);
            Assert.Equal(first.Id, Next().Id);
            await a.Driver.Handle(first.Id, default);
            var restored = a.Runs.Get(first.Id);
            Assert.True(restored.Review!.Restored);
            Assert.Equal(Reviewer.User, a.CurrentReviewer);
            Assert.Equal(Stage.Blocked, restored.Stage);
            Assert.Null(DispatchPolicy.Next(a.Runs.List()));
            Assert.Null(restored.Pr);
            Assert.Equal(2, a.Turns);
            await a.Controls.Resume(Pilot.Work, first.Id, default);
            Assert.Equal(first.Id, Next().Id);
            await a.Driver.Handle(first.Id, default);
            Assert.Equal(0, b.Turns + c.Turns);
        }
        var recovered = a.Runs.Get(first.Id);
        Assert.Equal(Stage.Watching, recovered.Stage);
        Assert.Equal(a.Original, recovered.Thread);
        Assert.Equal(first.Branch, recovered.Branch);
        Assert.Equal(first.Worktree, recovered.Worktree);
        Assert.Equal(a.Evidence.Pr, recovered.Pr);
        Assert.Single(a.ThreadIds, thread => thread is null);
        Assert.Equal(2, a.Turns);
        Assert.Equal(1, a.Publications);
        Assert.False(recovered.ReviewerLocked);
        Assert.Equal(Reviewer.User, a.CurrentReviewer);
        if (autoReview)
        {
            Assert.True(recovered.Review!.Restored);
            Assert.Equal(lost.Dispatch, recovered.Review.Dispatch);
            // Recover, inspect, request the original reviewer, confirm independently.
            if (!loseConfirmation)
            {
                Assert.Equal([null, null, Reviewer.User, null], a.Requests.Skip(connections));
            }
        }
        a.Page = a.Current(CheckState.Pending);
        a.Advance();
        await a.Watch.Poll(default);
        Assert.Equal(second.Id, Next().Id);
        await b.Deliver(second.Id);
        Assert.Equal(Stage.Watching, b.Runs.Get(second.Id).Stage);
        Assert.Equal(third.Id, Next().Id);
        await c.Deliver(third.Id);
        Assert.Equal(Stage.Watching, c.Runs.Get(third.Id).Stage);
        Assert.Null(DispatchPolicy.Next(a.Runs.List()));
        b.Controls.Suspend(second.Id, Hold.Paused);
        c.Controls.Suspend(third.Id, Hold.Paused);

        a.Page = a.Current();
        a.Advance();
        a.Writes.AfterWrite = () => throw new Crash();
        await Assert.ThrowsAsync<Crash>(() => a.Watch.Poll(default));
        Assert.Equal(BoardAction.Advance, a.Runs.Get(first.Id).Intent!.Action);
        a.Writes.AfterWrite = null;
        await a.Watch.Recover(default);
        await a.Watch.Recover(default);
        Assert.Equal("Validate", a.Pilot.Story.Column);
        Assert.True(a.Runs.Get(first.Id).VerifiedHandoff);
        Assert.Equal(1, a.Writes.Moves);
        Assert.Empty(a.Writes.Comments);
        Assert.Equal(1, a.Publications);
        Assert.Equal(2, a.Turns);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recovery_ShouldRequireTheSavedDispatchMarker_WhenCleanupOutlivesTheTurn(bool owned)
    {
        using var f = new RunnerFixture();
        var run = await f.Add(new(null, null, Reviewer.AutoReview));
        f.Reply = (r, requested) =>
        {
            if (r is { LastTurn: not null, Dispatch: null, Review.Restored: false })
            {
                f.ServerCompletedTurn = r.LastTurn;
                throw new Crash();
            }
            return requested ?? f.CurrentReviewer;
        };
        await Assert.ThrowsAsync<Crash>(() => f.Driver.Handle(run.Id, default));
        f.Reply = null;
        var saved = f.Runs.Get(run.Id);
        Assert.Null(saved.Dispatch);
        Assert.NotNull(saved.LastTurn);
        Assert.False(saved.Review!.Restored);
        if (!owned)
        {
            f.LastAssignment = "Another dispatch";
        }

        await f.Driver.Handle(run.Id, default);
        var recovered = f.Runs.Get(run.Id);
        Assert.Equal(owned ? Stage.Preparing : Stage.Blocked, recovered.Stage);
        Assert.Equal(owned, recovered.Review!.Restored);
        Assert.Equal(owned ? Reviewer.User : Reviewer.AutoReview, f.CurrentReviewer);
        Assert.Equal(1, f.Turns);
        Assert.Equal(0, f.Publications);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("manual")]
    [InlineData("foreign")]
    [InlineData("busy")]
    [InlineData("thread")]
    [InlineData("dispatch")]
    [InlineData("confirmation")]
    public async Task Recovery_ShouldHoldPublication_WhenTheReviewerScopeCannotBeVerified(string problem)
    {
        using var f = new RunnerFixture();
        bool manual = problem == "manual";
        if (manual)
        {
            f.CurrentReviewer = Reviewer.AutoReview;
        }

        var run = await f.Add(new(null, null, manual ? Reviewer.User : Reviewer.AutoReview));
        await LosePublicationReceipt(f, run.Id);
        int connections = f.Requests.Count;
        f.ReviewerMismatch = problem == "unknown";
        f.ForeignTurn = problem == "foreign";
        f.StillRunning = problem == "busy";
        f.WrongThread = problem == "thread";
        if (problem == "dispatch")
        {
            f.Runs.Update(run.Id, r => r with { Dispatch = Guid.NewGuid() });
        }

        if (problem == "confirmation")
        {
            f.Reply = (_, requested) => requested ?? Reviewer.AutoReview; // Reset acknowledged, but not retained.
        }

        await f.Driver.Handle(run.Id, default);
        var held = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Blocked, held.Stage);
        Assert.True(held.ReviewerLocked);
        Assert.Null(held.Pr);
        Assert.Equal(2, f.Turns);
        Assert.Equal(1, f.Publications);
        if (problem == "confirmation")
        {
            Assert.Equal([null, null, Reviewer.User, null], f.Requests.Skip(connections));
        }
        else
        {
            Assert.Null(Assert.Single(f.Requests.Skip(connections)));
        }
    }

    [Fact]
    public async Task Recovery_ShouldVerifyThePublishedPr_WhenManualResumeFollowsALostResponse()
    {
        using var f = new RunnerFixture();
        var run = await f.Add();
        await f.Driver.Handle(run.Id, default);
        f.AfterRemotePublication = _ => throw new IOException("Lost local response");
        await f.Driver.Handle(run.Id, default);
        Assert.Null(f.Runs.Get(run.Id).Pr);
        Assert.NotNull(f.Evidence.Pr);
        f.Controls.ConfirmStopped(run.Id);
        await f.Driver.Handle(run.Id, default);
        await f.Controls.Resume(Pilot.Work, run.Id, default);
        await f.Driver.Handle(run.Id, default);
        var recovered = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Watching, recovered.Stage);
        Assert.Equal(f.Evidence.Pr, recovered.Pr);
        Assert.Equal(f.Original, recovered.Thread);
        Assert.Equal(1, f.Publications);
        Assert.Equal(2, f.Turns);
    }

    private static async Task<Run> ResumeDeliveredWork(RunnerFixture f)
    {
        f.Takeover = true;
        var run = await f.Add();
        await f.Driver.Handle(run.Id, default);
        f.Takeover = false;
        f.Evidence = new(true, f.Revision, f.Revision, false,
            new("reader", 123, "Already delivered", "active", Pilot.Remote + "/pullrequest/123", f.Revision), true);
        return await f.Controls.Resume(Pilot.Work, run.Id, default);
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("interrupted")]
    [InlineData("failed")]
    public async Task Recovery_ShouldKeepStoryReadOnly_WhenVerificationCannotFinish(string failure)
    {
        using var f = new RunnerFixture();
        var run = await ResumeDeliveredWork(f);
        string previous = $"[studio-flow:{run.Id:N}:Environment]";
        f.Runs.Update(run.Id, r => r with { Reported = [previous] });
        f.Denied = failure == "denied";
        f.PermissionInterrupted = failure == "interrupted";
        f.TestSuccess = failure != "failed";
        await f.Driver.Handle(run.Id, default);
        await f.Watch.Poll(default);
        var stopped = f.Runs.Get(run.Id);
        Assert.Equal(Purpose.Verify, stopped.Purpose);
        Assert.Equal(Stage.Blocked, stopped.Stage);
        Assert.False(stopped.LocalPassed);
        Assert.Empty(f.Writes.Comments);
        Assert.Null(stopped.Blocker);
        // A stale pending report cannot authorize a write, even at the final boundary.
        var stale = f.Runs.Update(run.Id, r => r with { Blocker = Blocker.Access });
        await f.Board.Report(stale, default);
        await f.Board.Report(stale with { Purpose = Purpose.Implement }, default);
        await f.Watch.Poll(default);
        Assert.Empty(f.Writes.Comments);
        Assert.Equal(0, f.Writes.Moves);
        Assert.Equal(0, f.Publications);
        var final = f.Runs.Get(run.Id);
        Assert.Null(final.Intent);
        Assert.Equal(previous, Assert.Single(final.Reported));
    }

    [Theory]
    [InlineData("unavailable")]
    [InlineData("denied")]
    [InlineData("dirty")]
    [InlineData("head")]
    [InlineData("replaced")]
    public async Task Resume_ShouldPreserveVerificationOnly_WhenTheDeliveredCheckoutCannotBeReverified(string problem)
    {
        using var f = new RunnerFixture();
        var run = await ResumeDeliveredWork(f);
        f.Denied = true;
        await f.Driver.Handle(run.Id, default);
        f.Denied = false;
        var failed = f.Runs.Get(run.Id);
        Assert.Equal(Purpose.Verify, failed.Purpose);
        Assert.True(failed.PermissionStopped);
        int turns = f.Turns;
        var original = f.Evidence;
        var other = new string('e', 40);
        f.Evidence = problem switch
        {
            "dirty" => original with { Dirty = true },
            "head" => original with { Head = other },
            "replaced" => original with { Head = other, RemoteHead = other, Pr = original.Pr! with { Revision = other } },
            _ => original
        };
        int inspected = 0;
        f.BeforeInspect = candidate =>
        {
            Assert.Equal(Purpose.Verify, candidate.Purpose);
            Assert.Equal(Purpose.Verify, f.Runs.Get(run.Id).Purpose);
            inspected++;
            if (problem == "unavailable")
            {
                throw new IOException("Checkout unavailable.");
            }

            if (problem == "denied")
            {
                throw new FlowException("Permission denied.", denied: true);
            }
        };
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt == 1)
            {
                f.Controls.Suspend(run.Id, Hold.Paused);
            }

            var resumed = await f.Controls.Resume(Pilot.Work, run.Id, default);
            Assert.Equal(Purpose.Verify, resumed.Purpose);
            await f.Driver.Handle(run.Id, default);
            await f.Watch.Recover(default);
            await f.Watch.Poll(default);
            var held = f.Runs.Get(run.Id);
            Assert.Equal(Stage.Blocked, held.Stage);
            Assert.Equal(Purpose.Verify, held.Purpose);
            Assert.Equal(failed.Head, held.Head);
            Assert.Null(held.Blocker);
            Assert.Null(held.Intent);
            Assert.Null(held.Publication);
            Assert.Equal(turns, f.Turns);
            Assert.Equal(0, f.Publications);
            Assert.Empty(f.Writes.Comments);
            Assert.Equal(0, f.Writes.Moves);
        }
        Assert.Equal(2, inspected);
        f.Evidence = original;
        f.BeforeInspect = null;
        await f.Controls.Resume(Pilot.Work, run.Id, default);
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(turns + 1, f.Turns);
        Assert.Contains("Verify only.", f.LastAssignment);
        Assert.Equal(Purpose.Verify, f.Runs.Get(run.Id).Purpose);
        Assert.Equal(0, f.Publications);
    }

    [Fact]
    public async Task Recovery_ShouldReadBackAnEarlierIntent_WhenTheCurrentPurposeIsVerify()
    {
        using var f = new RunnerFixture { Denied = true };
        var run = await f.Add();
        await f.Driver.Handle(run.Id, default);
        f.Writes.AfterWrite = () => throw new Crash();
        await Assert.ThrowsAsync<Crash>(() => f.Watch.Poll(default));
        var sent = Assert.Single(f.Writes.Comments);
        f.Runs.Update(run.Id, r => r with { Purpose = Purpose.Verify });
        f.Writes.AfterWrite = null;
        await f.Watch.Recover(default);
        await f.Watch.Poll(default);
        var reconciled = f.Runs.Get(run.Id);
        Assert.Null(reconciled.Intent);
        Assert.Equal(sent.Marker, Assert.Single(reconciled.Reported));
        Assert.Single(f.Writes.Comments);
        Assert.Equal(0, f.Writes.Moves);
    }

    [Fact]
    public async Task Recovery_ShouldWithholdPublicationAuthority_WhenVerifyingAHumanDelivery()
    {
        using var f = new RunnerFixture();
        var run = await ResumeDeliveredWork(f);
        await f.Driver.Handle(run.Id, default);
        var verified = f.Runs.Get(run.Id);
        Assert.Equal(Purpose.Verify, verified.Purpose);
        Assert.Contains("Verify only.", f.LastAssignment);
        Assert.DoesNotContain("Edit, test", f.LastAssignment);
        Assert.DoesNotContain("Push only", f.LastAssignment);
        Assert.True(verified.LocalPassed);
        Assert.Null(verified.Publication);
        Assert.False(verified.VerifiedHandoff);
        await f.Watch.Poll(default);
        Assert.Equal(0, f.Publications);
        Assert.Equal(0, f.Writes.Moves);
        Assert.Empty(f.Writes.Comments);
    }

    [Fact]
    public async Task Recovery_ShouldReportOneLocalBlocker_WhenAppServerCannotStart()
    {
        using var f = new RunnerFixture { InitializeFailed = true };
        var run = await f.Add();
        await f.Driver.Handle(run.Id, default);
        await f.Watch.Poll(default);
        await f.Watch.Poll(default);
        var comment = Assert.Single(f.Writes.Comments);
        Assert.Contains("repair", comment.Message);
        Assert.Contains(run.Id.ToString(), comment.Link);
        Assert.Equal(0, f.Turns);
        Assert.Equal(0, f.Writes.Moves);
    }

    [Fact]
    public async Task Recovery_ShouldAvoidDuplicateComments_WhenBlockerAcknowledgmentIsLost()
    {
        using var f = new RunnerFixture { Denied = true };
        var run = await f.Add();
        await f.Driver.Handle(run.Id, default);
        f.Writes.AfterWrite = () => throw new Crash();
        await Assert.ThrowsAsync<Crash>(() => f.Watch.Poll(default));
        Assert.Equal(BoardAction.Comment, f.Runs.Get(run.Id).Intent!.Action);
        await Assert.ThrowsAsync<FlowException>(() => f.Controls.Resume(Pilot.Work, run.Id, default));
        f.Writes.AfterWrite = null;
        await f.Watch.Recover(default);
        await f.Watch.Poll(default);
        var restored = f.Runs.Get(run.Id);
        Assert.True(restored.PermissionStopped);
        Assert.Null(restored.Intent);
        Assert.Single(restored.Reported);
        Assert.Equal(Stage.Blocked, restored.Stage);
        Assert.Contains(run.Id.ToString(), Assert.Single(f.Writes.Comments).Link);
        Assert.Equal("Build", f.Pilot.Story.Column);
        Assert.Equal(1, f.Turns);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
    }
}
