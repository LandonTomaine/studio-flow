using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

// No external PR, Codex or sample repo calls. The fixture retains the simulated
// remote service and original conversation while each driver reopens RunFiles.
public sealed class PublicationRecoveryTests
{
    private sealed class ProcessExited : Exception;

    [Fact]
    public async Task Publication_ShouldRequireTheStoryLink_WhenBranchAndHeadMatch()
    {
        using var f = new RunnerFixture();
        var run = await f.ExistingV1();
        f.BeforeInspect = _ =>
        {
            if (f.Evidence.Pr is not null)
            {
                throw new ProcessExited();
            }
        };
        using (f.Runs.RunnerLease())
        {
            await Assert.ThrowsAsync<ProcessExited>(() => f.Driver.Handle(run.Id, default));
        }

        Assert.Null(f.Runs.Get(run.Id).Pr);
        Assert.Equal(f.Runs.Get(run.Id).Tested?.Revision, f.Evidence.Pr?.Revision);
        f.BeforeInspect = null;
        f.Evidence = f.Evidence with { Linked = false };
        using (f.Runs.RunnerLease())
        {
            await f.Driver.Handle(run.Id, default);
        }

        var blocked = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Blocked, blocked.Stage);
        Assert.Contains("linked", blocked.Message);
        Assert.Null(blocked.Pr);
        Assert.False(blocked.Linked);
        Assert.Null(blocked.NextPoll);
        Assert.Equal(f.Original, blocked.Thread);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Single(f.ThreadIds);
        Assert.Equal(1, f.Created);
        Assert.Equal(1, f.Turns);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recovery_ShouldFindTheExistingPr_WhenPublicationOutlivesItsReceipt(bool beforeTurnResult)
    {
        using var f = new RunnerFixture();
        var queued = await f.ExistingV1();
        var published = new List<(Guid Run, string Branch, string Worktree, int Pr)>();
        f.AfterRemotePublication = state =>
        {
            var remote = Assert.IsType<StudioFlow.Application.Boards.PullRequest>(f.Evidence.Pr);
            Assert.True(f.Evidence.Linked);
            Assert.Equal(state.Head, remote.Revision);
            Assert.Equal(state.Tested!.Revision, remote.Revision);
            Assert.Equal(state.ActiveTurn, state.Tested.Turn);
            Assert.Equal(f.Original, state.Thread);
            Assert.Null(state.Pr);
            published.Add((state.Id, state.Branch, state.Worktree, remote.Number));
            // The server has finished the same turn, even if its completion
            // message has not yet been observed by the local process.
            f.ServerCompletedTurn = state.ActiveTurn;
            if (beforeTurnResult)
            {
                throw new ProcessExited();
            }
        };
        f.BeforeInspect = state =>
        {
            if (f.Evidence.Pr is null)
            {
                return;
            }

            Assert.False(beforeTurnResult);
            Assert.Equal(f.ServerCompletedTurn, state.LastTurn);
            Assert.Null(state.ActiveTurn);
            throw new ProcessExited();
        };
        using (f.Runs.RunnerLease())
        {
            await Assert.ThrowsAsync<ProcessExited>(() => f.Driver.Handle(queued.Id, default));
        }

        var stopped = f.Runs.Get(queued.Id);
        Assert.Equal(Stage.Driving, stopped.Stage);
        Assert.Null(stopped.Pr);
        Assert.False(stopped.Linked);
        Assert.Null(stopped.RemoteHead);
        Assert.Null(stopped.NextPoll);
        Assert.Equal(beforeTurnResult, stopped.Dispatch.HasValue);
        Assert.Equal("turn-1", stopped.ActiveTurn ?? stopped.LastTurn);
        Assert.Equal("turn-1", stopped.Tested?.Turn);
        Assert.Equal(f.Revision, stopped.Tested?.Revision);
        Assert.True(stopped.Tested?.Passed);
        Assert.Equal(f.Original, stopped.Thread);
        Assert.Equal((queued.Id, queued.Branch, queued.Worktree, 123), Assert.Single(published));

        // Start a fresh driver under a new lease. The first remote read has
        // to recover the PR by the existing branch without a local PR number.
        var lookups = 0;
        f.BeforeInspect = state =>
        {
            Assert.Equal(queued.Id, state.Id);
            Assert.Equal(queued.Branch, state.Branch);
            Assert.Equal(queued.Worktree, state.Worktree);
            Assert.Equal(f.Original, state.Thread);
            if (++lookups == 1)
            {
                Assert.Null(state.Pr);
            }
        };
        f.Advance(1);
        using (f.Runs.RunnerLease())
        {
            var next = DispatchPolicy.Next(f.Runs.List());
            Assert.Equal(queued.Id, next?.Id);
            await f.Driver.Handle(queued.Id, default);
        }

        var recovered = Assert.Single(f.Runs.List());
        Assert.True(lookups > 0);
        Assert.Equal(queued.Id, recovered.Id);
        Assert.Equal(queued.Branch, recovered.Branch);
        Assert.Equal(queued.Worktree, recovered.Worktree);
        Assert.Equal(stopped.Thread, recovered.Thread);
        Assert.Equal("turn-1", recovered.LastTurn);
        Assert.Null(recovered.Dispatch);
        Assert.Null(recovered.ActiveTurn);
        Assert.Equal(stopped.Tested, recovered.Tested);
        Assert.Equal(f.Revision, recovered.RemoteHead);
        Assert.True(recovered.TestedHead);
        Assert.True(recovered.Linked);
        Assert.Equal(f.Evidence.Pr, recovered.Pr);
        Assert.Equal(123, recovered.Pr?.Number);
        Assert.Equal(Stage.Watching, recovered.Stage);
        Assert.Equal(f.GetUtcNow().AddMinutes(5), recovered.NextPoll);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Equal(1, f.Created);
        Assert.Single(published);
        Assert.Equal(1, f.Turns);
        Assert.Equal(1, recovered.ModelTurns);
        Assert.Single(f.ThreadIds, t => t is null);
        if (beforeTurnResult)
        {
            Assert.Collection(f.ThreadIds, t => Assert.Null(t), t => Assert.Equal(f.Original, t));
        }
        else
        {
            Assert.Single(f.ThreadIds);
        }
    }
}
