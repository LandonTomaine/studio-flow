using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.ControlRunner;

public interface IRunnerFiles : IRuns
{
    IDisposable RunnerLease();
    IDisposable ControlLock();
    void Beat(Heartbeat value);
    bool RunnerEnabled();
    void SaveRunnerEnabled(bool enabled);
}

public interface IRunnerStart
{
    void Start(Guid reservation);
}

public sealed record RunnerStatus(RunnerMode Mode, Guid Version, Guid? Active);
public sealed record RunnerStep(Guid? Start, bool Poll, bool Exit);

// A short lock orders commands and dispatch claims. Only the lifetime file
// lease grants ownership. Neither a heartbeat nor a PID grants control.
public sealed class ControlRunner(IRunnerFiles files, IRunnerStart? launcher, TimeProvider clock)
{
    private DateTimeOffset Now => clock.GetUtcNow();
    public const string Disabled = "Enable runner and queueing in Project settings.";
    public const string StartFirst = "Start the runner before queueing a story.";
    public bool Enabled => files.RunnerEnabled();
    public bool CanQueue => Enabled && Status().Mode is RunnerMode.Running or RunnerMode.Paused;

    public void SetEnabled(bool enabled)
    {
        using var gate = files.ControlLock();
        if (!enabled && Status().Mode != RunnerMode.Offline)
        {
            throw new FlowException("Stop the runner before turning queueing off.");
        }

        files.SaveRunnerEnabled(enabled);
    }

    public RunnerStatus Status()
    {
        try
        {
            return Inspect();
        }
        catch (Exception error) when (error is FlowException or IOException or UnauthorizedAccessException)
        {
            return new(RunnerMode.Unconfirmed, Guid.Empty, null);
        }
    }

    private RunnerStatus Inspect()
    {
        var saved = files.Heartbeat();
        var held = files.RunnerOwnsSlot();
        var version = saved?.Version ?? Guid.Empty;
        bool fresh = saved is not null && saved.At <= Now.AddSeconds(1) && Now - saved.At < TimeSpan.FromSeconds(25);
        if (!held)
        {
            return new(fresh && saved?.Mode == RunnerMode.Starting ? RunnerMode.Starting : RunnerMode.Offline, version, null);
        }

        if (!fresh || saved!.Owner == Guid.Empty || version == Guid.Empty || saved.Process <= 0 ||
            saved.Mode is not (RunnerMode.Running or RunnerMode.Paused or RunnerMode.Draining or RunnerMode.Stopping))
        {
            return new(RunnerMode.Unconfirmed, version, null);
        }

        return new(saved.Mode, version, saved.Active);
    }

    public void Request(string command, Guid version)
    {
        using var gate = files.ControlLock();
        var status = Status();
        if (version != status.Version)
        {
            throw Changed();
        }

        if (command is "start" or "resume" && !Enabled)
        {
            throw new FlowException(Disabled);
        }

        if (command == "start" && status.Mode == RunnerMode.Offline)
        {
            if (launcher is null)
            {
                throw new FlowException("This site cannot start the runner. Open the local build.");
            }

            var reservation = Guid.NewGuid();
            using (files.RunnerLease())
            {
                files.Beat(new(Now, 0, null) { Mode = RunnerMode.Starting, Owner = reservation, Version = Guid.NewGuid() });
            }

            try
            {
                launcher.Start(reservation);
            }
            catch (FlowException)
            {
                Offline();
                throw;
            }
            return;
        }
        var mode = (status.Mode, command) switch
        {
            (RunnerMode.Running, "pause") => RunnerMode.Paused,
            (RunnerMode.Paused, "resume") => RunnerMode.Running,
            (RunnerMode.Running or RunnerMode.Paused, "drain") => RunnerMode.Draining,
            (RunnerMode.Running or RunnerMode.Paused, "stop") when status.Active is null => RunnerMode.Stopping,
            (RunnerMode.Running or RunnerMode.Paused, "stop") =>
                throw new FlowException("A ticket is running. Choose Drain to exit after the current turn."),
            _ => throw Changed()
        };
        // Control requests cannot refresh the owner's publication authority.
        files.Beat(files.Heartbeat()! with { Mode = mode, Version = Guid.NewGuid() });
    }

    public Session Open(int process, Guid? reservation)
    {
        using var gate = files.ControlLock();
        var state = Status();
        if (process <= 0 || (reservation.HasValue
            ? state.Mode != RunnerMode.Starting || reservation == Guid.Empty || files.Heartbeat()?.Owner != reservation
            : state.Mode != RunnerMode.Offline))
        {
            throw Changed();
        }

        var lease = files.RunnerLease();
        try
        {
            var id = Guid.NewGuid();
            files.Beat(new(Now, process, null) { Owner = id, Version = Guid.NewGuid(), Mode = RunnerMode.Running });
            return new(this, id, lease);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public sealed class Session : IDisposable
    {
        private readonly ControlRunner control;
        private readonly Guid owner;
        private IDisposable? lease;

        internal Session(ControlRunner control, Guid owner, IDisposable lease)
        {
            this.control = control;
            this.owner = owner;
            this.lease = lease;
        }

        public RunnerStep Tick(bool executing, bool polling, bool pollDue, bool recovering = false) =>
            control.Tick(owner, executing, polling, pollDue, recovering);

        public void Dispose()
        {
            using var held = Interlocked.Exchange(ref lease, null);
            if (held is not null)
            {
                control.Close(owner);
            }
        }
    }

    private RunnerStep Tick(Guid owner, bool executing, bool polling, bool pollDue, bool recovering)
    {
        using var gate = files.ControlLock();
        var beat = files.Heartbeat();
        if (beat?.Owner != owner || executing && beat.Active is null)
        {
            throw Changed();
        }

        bool admit = beat.Mode == RunnerMode.Running && !recovering;
        var next = admit && !executing ? DispatchPolicy.Next(files.List())?.Id : null;
        var active = executing ? beat.Active : next;
        if (active != beat.Active || Now - beat.At >= TimeSpan.FromSeconds(8))
        {
            files.Beat(beat with { Active = active, At = Now });
        }

        return new(next, admit && !polling && pollDue,
            !executing && !polling && beat.Mode is RunnerMode.Stopping or RunnerMode.Draining);
    }

    private void Close(Guid owner)
    {
        using var gate = files.ControlLock();
        if (files.Heartbeat()?.Owner == owner)
        {
            Offline();
        }
    }

    private void Offline() => files.Beat(new(DateTimeOffset.MinValue, 0, null) { Version = Guid.NewGuid() });
    private static FlowException Changed() => new("The runner changed. Refresh and check its status before trying again.");
}
