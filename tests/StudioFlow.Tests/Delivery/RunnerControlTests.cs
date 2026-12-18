using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.ControlRunner;
using StudioFlow.Application.Projects;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class RunnerControlTests
{
    private sealed class Launch : IRunnerStart
    {
        public readonly List<Guid> Requests = [];
        public bool Fail;
        public void Start(Guid reservation)
        {
            Requests.Add(reservation);
            if (Fail)
            {
                throw new FlowException("Runner build missing.");
            }
        }
    }

    [Fact]
    public void Runner_ShouldRejectAStaleStart_WhenQueueingIsDisabled()
    {
        using var f = new RunnerFixture();
        var launch = new Launch();
        var web = new ControlRunner(f.Runs, launch, f);

        Assert.Throws<FlowException>(() => web.Request("start", web.Status().Version));
        Assert.Empty(launch.Requests);
    }

    [Fact]
    public void Runner_ShouldRetainVisibility_WhenTheOwnerHasNotStopped()
    {
        using var f = new RunnerFixture();
        var web = new ControlRunner(f.Runs, new Launch(), f);
        var owner = new ControlRunner(f.Runs, null, f);
        Assert.False(web.Enabled);
        web.SetEnabled(true);
        Assert.True(owner.Enabled);
        Assert.False(web.CanQueue);
        using (owner.Open(123, null))
        {
            Assert.True(web.CanQueue);
            web.Request("pause", web.Status().Version);
            Assert.True(web.CanQueue);
            Assert.Throws<FlowException>(() => web.SetEnabled(false));
            Assert.True(owner.Enabled);
            f.Advance();
            Assert.False(web.CanQueue);
            Assert.Throws<FlowException>(() => web.SetEnabled(false));
            Assert.True(owner.Enabled);
        }

        web.SetEnabled(false);
        Assert.False(owner.Enabled);
        Assert.Throws<FlowException>(() => web.Request("start", web.Status().Version));
    }

    [Fact]
    public async Task Runner_ShouldLaunchOnlyOneOwner_WhenTwoSitesStartTogether()
    {
        using var f = new RunnerFixture();
        var launch = new Launch();
        var first = new ControlRunner(f.Runs, launch, f);
        var other = new ControlRunner(f.Runs, launch, f);
        first.SetEnabled(true);
        var version = first.Status().Version;
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Start(ControlRunner control)
        {
            await go.Task;
            try
            {
                control.Request("start", version);
                return true;
            }
            catch (FlowException)
            {
                return false;
            }
        }
        var a = Start(first);
        var b = Start(other);
        go.SetResult();
        var result = await Task.WhenAll(a, b);
        Assert.NotEqual(result[0], result[1]);
        using var owner = first.Open(123, Assert.Single(launch.Requests));
        Assert.Throws<FlowException>(() => other.Open(456, null));
        Assert.Equal(RunnerMode.Running, other.Status().Mode);
    }

    [Fact]
    public void Runner_ShouldRefuseNewOwnership_WhenTheSavedStatusCannotBeRead()
    {
        using var f = new RunnerFixture();
        var launch = new Launch();
        var web = new ControlRunner(f.Runs, launch, f);
        web.SetEnabled(true);
        web.Request("start", Guid.Empty);
        var path = Path.Join(f.Folder, "runner", "status.json");
        File.WriteAllText(path, "{broken");
        Assert.Equal(RunnerMode.Unconfirmed, web.Status().Mode);
        Assert.Throws<FlowException>(() => web.Request("start", Guid.Empty));
        Assert.Throws<FlowException>(() => web.Open(123, Assert.Single(launch.Requests)));
        Assert.Equal("{broken", File.ReadAllText(path));
    }

    [Fact]
    public void Runner_ShouldRequireOneCurrentReservation_WhenStartIsReplayedOrDelayed()
    {
        using var f = new RunnerFixture();
        var launch = new Launch();
        var web = new ControlRunner(f.Runs, launch, f);
        var runner = new ControlRunner(f.Runs, null, f);
        web.SetEnabled(true);
        var page = web.Status();
        Assert.Equal(RunnerMode.Offline, page.Mode);
        web.Request("start", page.Version);
        Assert.Equal(RunnerMode.Starting, web.Status().Mode);
        Assert.Throws<FlowException>(() => web.SetEnabled(false));
        Assert.Throws<FlowException>(() => web.Request("start", page.Version));
        Assert.Throws<FlowException>(() => web.Request("start", web.Status().Version));
        Assert.Throws<FlowException>(() => runner.Open(2, null));
        var old = Assert.Single(launch.Requests);
        Assert.NotEqual(old, web.Status().Version);
        Assert.Throws<FlowException>(() => runner.Open(2, web.Status().Version));
        f.Advance();
        Assert.Equal(RunnerMode.Offline, web.Status().Mode);
        web.Request("start", web.Status().Version);
        Assert.Throws<FlowException>(() => runner.Open(2, old));
        using (runner.Open(3, launch.Requests[1]))
        {
            Assert.Equal(RunnerMode.Running, web.Status().Mode);
            Assert.Throws<FlowException>(() => runner.Open(4, null));
            Assert.Throws<FlowException>(() => web.Request("start", web.Status().Version));
            f.Advance();
            Assert.Equal(RunnerMode.Unconfirmed, web.Status().Mode);
            Assert.Throws<FlowException>(() => web.Request("start", web.Status().Version));
            Assert.Throws<FlowException>(() => web.Request("stop", web.Status().Version));
            Assert.Equal(2, launch.Requests.Count);
        }
        Assert.Equal(RunnerMode.Offline, web.Status().Mode);
    }

    [Fact]
    public async Task Runner_ShouldLeaveActiveWorkAloneAndPreserveTheQueue_WhenPausedThenDrained()
    {
        using var f = new RunnerFixture();
        var a = await f.Add();
        var service = new ControlRunner(f.Runs, null, f);
        service.SetEnabled(true);
        using var session = service.Open(123, null);
        Assert.Equal(new RunnerStep(null, false, false), session.Tick(false, true, true, recovering: true));
        Assert.Equal(new RunnerStep(a.Id, true, false), session.Tick(false, false, true));
        var before = f.Runs.Heartbeat()!;
        Assert.Equal(a.Id, before.Active);
        Assert.Throws<FlowException>(() => service.Request("stop", before.Version));
        service.Request("pause", before.Version);
        Assert.Equal(RunnerMode.Paused, service.Status().Mode);
        Assert.Equal(before.At, f.Runs.Heartbeat()!.At);
        Assert.Equal(new RunnerStep(null, false, false), session.Tick(true, true, true));
        Assert.Equal(a.Id, service.Status().Active);
        Assert.Throws<FlowException>(() => service.Request("resume", before.Version));

        f.Pilot.Story = f.Pilot.Story with { Id = 12 };
        f.Pilot.Ready();
        var b = await f.Add();
        f.Runs.Update(a.Id, r => r with { Stage = Stage.Watching });
        Assert.Equal(new RunnerStep(null, false, false), session.Tick(false, false, true));
        Assert.Null(service.Status().Active);
        service.Request("resume", service.Status().Version);
        Assert.Equal(b.Id, session.Tick(false, false, false).Start);
        service.Request("drain", service.Status().Version);
        Assert.Equal(RunnerMode.Draining, service.Status().Mode);
        Assert.False(session.Tick(true, false, true).Exit);
        Assert.False(session.Tick(false, true, true).Exit);
        Assert.Equal(new RunnerStep(null, false, true), session.Tick(false, false, true));
        Assert.Equal(Stage.Queued, f.Runs.Get(b.Id).Stage);
        Assert.False(f.Runs.Get(b.Id).Held);
        Assert.Throws<FlowException>(() => service.Request("resume", service.Status().Version));
        Assert.Equal(0, f.Turns);
    }

    [Fact]
    public async Task Runner_ShouldStopBeforeDispatchAndRejectStaleControls_WhenIdle()
    {
        using var f = new RunnerFixture();
        var run = await f.Add();
        var launch = new Launch { Fail = true };
        var service = new ControlRunner(f.Runs, launch, f);
        service.SetEnabled(true);
        Assert.Throws<FlowException>(() => service.Request("start", service.Status().Version));
        Assert.Equal(RunnerMode.Offline, service.Status().Mode);
        Guid old;
        using (var session = service.Open(123, null))
        {
            old = service.Status().Version;
            Assert.Throws<FlowException>(() => service.Request("start --other", old));
            service.Request("stop", old);
            Assert.Equal(RunnerMode.Stopping, service.Status().Mode);
            Assert.Equal(new RunnerStep(null, false, true), session.Tick(false, false, true));
        }
        using var restarted = service.Open(123, null);
        Assert.Throws<FlowException>(() => service.Request("pause", old));
        Assert.Equal(run.Id, restarted.Tick(false, false, false).Start);
        Assert.Single(launch.Requests);
    }
}
