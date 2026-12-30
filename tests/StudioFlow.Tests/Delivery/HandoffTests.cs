using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class HandoffTests
{
    [Fact]
    public async Task Handoff_ShouldRequireManualResume_WhenTheNativeWriterReleases()
    {
        using var f = new RunnerFixture { Takeover = true };
        var request = await f.Add();
        await f.Driver.Handle(request.Id, default);
        f.Takeover = false;
        f.WriterBusy = true;
        await f.Controls.Resume(Pilot.Work, request.Id, default);
        await f.Driver.Handle(request.Id, default);
        var held = f.Runs.Get(request.Id);
        Assert.True(held.AwaitingWriter);
        Assert.Contains("Resume ticket", held.Guidance);
        Assert.Equal(1, held.ModelTurns);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        f.WriterBusy = false;
        f.Advance(40);
        await f.Watch.Poll(default);
        await f.Driver.Handle(request.Id, default);
        Assert.Equal(1, f.Turns);
        await f.Controls.Resume(Pilot.Work, request.Id, default);
        await f.Deliver(request.Id);
        var resumed = f.Runs.Get(request.Id);
        Assert.Equal(f.Original, resumed.Thread);
        Assert.Equal(held.Branch, resumed.Branch);
        Assert.Equal(held.Worktree, resumed.Worktree);
        Assert.Equal(1, f.Created);
        Assert.Equal(3, f.Turns);
        Assert.Equal(Stage.Watching, resumed.Stage);
    }

    [Fact]
    public async Task Interruption_ShouldReserveTheSlot_WhenStoppingIsUnconfirmed()
    {
        using var f = new RunnerFixture();
        var request = await f.Add();
        await f.Driver.Handle(request.Id, default);
        f.Runs.Update(request.Id, r => r with
        {
            Stage = Stage.Blocked,
            Hold = Hold.TakenOver,
            ActiveTurn = "turn-1",
            Dispatch = Guid.NewGuid(),
            Interruption = Interruption.Failed
        });
        var other = request with { Id = Guid.NewGuid(), Story = 12 };
        Assert.Null(DispatchPolicy.Next([f.Runs.Get(request.Id), other]));
        await Assert.ThrowsAsync<FlowException>(() => f.Controls.Resume(Pilot.Work, request.Id, default));
        f.Controls.ConfirmStopped(request.Id);
        Assert.Equal(request.Id, DispatchPolicy.Next([f.Runs.Get(request.Id), other])?.Id);
        f.StillRunning = true;
        await f.Driver.Handle(request.Id, default);
        var safe = f.Runs.Get(request.Id);
        Assert.True(f.Interrupted);
        Assert.True(safe.Held);
        Assert.Equal(Interruption.Confirmed, safe.Interruption);
        Assert.Equal(other.Id, DispatchPolicy.Next([safe, other])?.Id);
        Assert.Equal(1, f.Turns);
    }

    [Fact]
    public async Task Interruption_ShouldLeaveOtherWorkAlone_WhenTheLastTurnIsForeign()
    {
        using var f = new RunnerFixture();
        var request = await f.Add();
        await f.Driver.Handle(request.Id, default);
        f.Runs.Update(request.Id, r => r with
        {
            Stage = Stage.Driving,
            ActiveTurn = "runner-previous",
            Dispatch = Guid.NewGuid(),
            Hold = Hold.Stopped,
            Interruption = Interruption.Pending
        });
        f.StillRunning = true;
        f.ForeignTurn = true;
        await f.Driver.Handle(request.Id, default);
        var state = f.Runs.Get(request.Id);
        Assert.True(state.Held);
        Assert.False(f.Interrupted);
        Assert.Equal(Interruption.Failed, state.Interruption);
        Assert.Equal(1, f.Turns);
    }
}
