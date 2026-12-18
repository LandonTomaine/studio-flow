using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
if (args is ["--publish", var runId, var dispatch, var proof])
{
    try
    {
        if (!Guid.TryParseExact(runId, "D", out var run) || !Guid.TryParseExact(dispatch, "D", out var attempt) ||
            !Guid.TryParseExact(Environment.GetEnvironmentVariable("CODEX_THREAD_ID"), "D", out var thread))
        {
            throw new FlowException("Use the publication command only in the assigned Codex turn.");
        }

        using var client = new Studio();
        await client.Publish.Handle(run, attempt, thread, Environment.CurrentDirectory, proof, stop.Token);
        Console.WriteLine("Verified the assigned branch and linked open PR. The runner will reconcile the result.");
        return 0;
    }
    catch (FlowException e)
    {
        Console.Error.WriteLine(e.Denied ? StudioFlow.Application.Delivery.PublishStory.PublishStory.SignIn :
            "Could not confirm the checked publication. Review the original run, assigned checkout and evidence file.");
        return 2;
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or
        System.Text.Json.JsonException or FormatException or OperationCanceledException or ArgumentException)
    {
        Console.Error.WriteLine("Publication stopped. Verify the original run and remote before resuming.");
        return 2;
    }
}
Guid? reviewRun = null;
Guid? terminalRun = null;
Guid? reservation = null;
if (args.Length != 0)
{
    if (args is not ["--auto-review-run" or "--terminal-run" or "--start", var value] || !Guid.TryParseExact(value, "D", out var id) || id == Guid.Empty)
    {
        Console.Error.WriteLine("Usage: StudioFlow.Runner [--auto-review-run RUN-ID | --terminal-run RUN-ID]");
        return 2;
    }
    if (args[0] == "--start")
    {
        reservation = id;
    }
    else if (args[0] == "--terminal-run")
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("Native command review requires an interactive terminal.");
            return 2;
        }
        terminalRun = id;
    }
    else
    {
        reviewRun = id;
    }
}
using var studio = new Studio(terminalRun: terminalRun);
try
{
    using var ownership = studio.Runner.Open(Environment.ProcessId, reservation);
    if ((reviewRun ?? terminalRun) is Guid selectedId)
    {
        var selected = studio.Runs.Get(selectedId);
        if (selected.Held || selected.Stage == StudioFlow.Application.Delivery.Stage.Closed)
        {
            throw new FlowException("The supplied run is held or closed. No reviewer was selected.");
        }

        if (terminalRun.HasValue && selected.Settings?.Reviewer == StudioFlow.Application.Delivery.Reviewer.AutoReview)
        {
            throw new FlowException("This ticket was queued with Auto-review. A terminal cannot replace its saved reviewer.");
        }

        if (reviewRun.HasValue)
        {
            studio.Drive.SelectAutoReview(selected);
        }

        var reviewer = terminalRun.HasValue ? "User at this terminal" : "Codex Auto-review for one delivery attempt";
        Console.WriteLine($"{reviewer} requested for #{selected.Story} only, run {selected.Id:D}. Native policies still apply.");
    }
    var ct = stop.Token;
    Console.WriteLine("Studio Flow runner · one local execution slot · Ctrl+C to exit");
    Task? execution = null;
    Task? poll = studio.Reviews.Recover(ct);
    bool recovering = true;
    var lastPoll = DateTimeOffset.MinValue;
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
    try
    {
        do
        {
            if (execution is { IsCompleted: true })
            {
                await execution;
                execution = null;
            }
            if (poll is { IsCompleted: true })
            {
                await poll;
                poll = null;
                recovering = false;
            }
            var now = DateTimeOffset.UtcNow;
            var step = ownership.Tick(execution is not null, poll is not null, now - lastPoll >= TimeSpan.FromSeconds(2), recovering);
            if (step.Exit)
            {
                break;
            }

            if (step.Poll)
            {
                lastPoll = now;
                poll = studio.Reviews.Poll(ct);
            }
            if (step.Start is Guid next)
            {
                execution = studio.Drive.Handle(next, ct);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
    finally
    {
        stop.Cancel();
        await Task.WhenAll(execution ?? Task.CompletedTask, poll ?? Task.CompletedTask);
    }
    return 0;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    return 0;
}
catch (FlowException e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}
