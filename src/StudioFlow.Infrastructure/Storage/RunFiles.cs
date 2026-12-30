using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.ControlRunner;
using StudioFlow.Application.Projects;

namespace StudioFlow.Infrastructure.Storage;

public sealed class RunFiles(LocalFiles files) : IRunnerFiles
{
    private string FileFor(Guid id) => files.PathFor($"runs/{id:N}.json");
    public string PathFor(Guid id) => files.PathFor($"worktrees/{id:N}");
    public IReadOnlyList<Run> List()
    {
        var folder = files.PathFor("runs");
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var runs = Directory.EnumerateFiles(folder, "*.json").Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(name => Guid.TryParseExact(name, "N", out _)).Select(name => Get(Guid.Parse(name))).ToArray();
        var successors = runs.Where(r => r.ContinuesRun.HasValue).ToDictionary(r => r.ContinuesRun!.Value, r => r.Id);
        return runs.Select(r => successors.TryGetValue(r.Id, out var next) ? r with { ContinuedIn = next } : r)
            .OrderBy(r => r.Created).ThenBy(r => r.Sequence).ToArray();
    }

    public Run Get(Guid id)
    {
        var run = LocalFiles.Optional<Run>(FileFor(id)) ?? throw new FlowException("Run not found.");
        if (run.Id != id || run.Schema is not (1 or 2) ||
            (run.Schema == 2) != (run.Policy is not null) || run is { Schema: 2, Sequence: <= 0 } || run.Worktree != PathFor(id) || run.Feature is <= 0 || run.Feature is null && !run.CodexDelivery || run.Story <= 0
            || run.Branch != (run.CodexDelivery ? "" : $"studio-flow/{run.Story}-{run.Id.ToString("N")[..10]}")
            || run.CodexDelivery && run.Policy is null
            || run.TicketType != "User Story" && !(run.CodexDelivery && run.TicketType == "Bug")
            || run.ContinuesRun is Guid priorRun && (!run.CodexDelivery || priorRun == Guid.Empty || priorRun == run.Id ||
                run.PreviousRunFolder != PathFor(priorRun))
            || run.ContinuesRun is null && run.PreviousRunFolder is not null
            || run.CodexReport is { } report && (!run.CodexDelivery || !Enum.IsDefined(report))
            || !Enum.IsDefined(run.Stage)
            || !Enum.IsDefined(run.Hold) || !Enum.IsDefined(run.Interruption) || !Enum.IsDefined(run.OriginalReviewer)
            || run.Review is { } scope && (scope.Thread != run.Thread || scope.Thread == Guid.Empty || scope.Dispatch == Guid.Empty
                || scope.Prior != run.OriginalReviewer || scope.Prior == Reviewer.Unknown
                || scope.Prior == Reviewer.AutoReview && run.Settings?.Reviewer != Reviewer.User
                || scope.Prior == run.Settings?.Reviewer))
        {
            throw new FlowException("Run identity or schema is invalid. Inspect the local state before resuming.");
        }

        if (run.Policy is { } policy)
        {
            _ = policy.Plan.Definitions();
            if (policy.Board == Guid.Empty || string.IsNullOrWhiteSpace(policy.Field) || !Enum.IsDefined(run.Purpose)
                || run.Intent is { } intent && (!Enum.IsDefined(intent.Action) || intent.Revision <= 0))
            {
                throw new FlowException("Check the saved board, dispatch and validation settings before resuming this story.");
            }
        }
        if (run.Settings is { } settings)
        {
            ModelChoice.Validate(settings);
        }

        if (run.ConfirmedSettings is { } confirmed)
        {
            ModelChoice.Validate(confirmed);
            if (run.Settings is null || confirmed.Model is null || confirmed.Reviewer is null)
            {
                throw new FlowException("The saved Codex confirmation is incomplete. Check this run before resuming.");
            }
        }

        // Older interrupted runs recorded the first verification request only in this message.
        if (run is
            {
                CodexDelivery: true, Stage: Stage.Blocked, CheckReviewer: false, Held: false,
                Blocker: null, PermissionStopped: false, AwaitingPermission: false,
                ActiveTurn: not null, Review: { Restored: false } pending,
                Message: "Confirm the prior runner turn has stopped before checking the reviewer."
            } && run.Dispatch == pending.Dispatch)
        {
            return run with { CheckReviewer = true };
        }

        return run;
    }

    public void Add(Run run)
    {
        using var guard = Acquire("runs/write.lock", true);
        var existing = List();
        if (existing.Any(other => other.Project == run.Project && other.Story == run.Story && other.Stage != Stage.Closed && other.ContinuedIn is null))
        {
            throw new FlowException("This story already has a run. Open that run to inspect it or resume it explicitly.");
        }

        Save(run with { Sequence = checked(existing.Select(r => r.Sequence).DefaultIfEmpty().Max() + 1) }, false);
    }

    public Run AddContinuation(Run original, DateTimeOffset now)
    {
        using var guard = Acquire("runs/write.lock", true);
        var history = List();
        var current = history.Single(r => r.Id == original.Id);
        if (current.ContinuedIn is Guid prior)
        {
            return history.Single(r => r.Id == prior);
        }

        if (!current.CanContinueInNewChat || current.LastTurn != original.LastTurn ||
            current.Thread != original.Thread || current.Hold != original.Hold ||
            current.Message != original.Message || current.ScopeHash != original.ScopeHash ||
            history.Any(r => r.Id != current.Id && r.Story == current.Story && r.Project == current.Project &&
                r.Stage != Stage.Closed && r.ContinuedIn is null))
        {
            throw new FlowException("The ticket changed. Reopen the latest run before continuing.");
        }

        var id = Guid.NewGuid();
        var next = new Run(id, current.Project, current.Feature, current.Story, current.Title, current.Target,
            current.Remote, current.Base, current.Workflow, current.Validate, current.ScopeHash, PathFor(id), "", now)
        {
            Schema = current.Schema,
            TicketType = current.TicketType,
            Sequence = checked(history.Max(r => r.Sequence) + 1),
            Policy = current.Policy,
            Settings = current.Settings,
            CodexDelivery = true,
            ContinuesRun = current.Id,
            Reported = current.Reported,
            PreviousRunFolder = current.Worktree,
            Purpose = Purpose.Recover
        }.Note(now, "Queue", "Queued in a new Codex chat. The previous chat and its files are preserved.");
        // The successor is the single durable record of the handback. The old run stays read-only.
        Save(next, false);
        return next;
    }

    public Run Update(Guid id, Func<Run, Run> change)
    {
        using var guard = Acquire("runs/write.lock", true);
        var prior = Get(id);
        var next = change(prior);
        if (next == prior)
        {
            return prior;
        }

        if (prior.CodexDelivery && prior.Stage == Stage.Closed && next.Stage != Stage.Closed)
        {
            throw new FlowException("This delivery has already ended.");
        }

        // A stale form or poll can outlive handback. Only the successor may change after that point.
        if (prior.CodexDelivery && (prior.RequiresNewChat || prior.Stage != Stage.Queued && next.Stage == Stage.Queued)
            && List().Any(r => r.ContinuesRun == prior.Id))
        {
            throw new FlowException("This ticket already continued in a new chat.");
        }

        if (next.Id != prior.Id || next.Project != prior.Project || next.Story != prior.Story || next.Feature != prior.Feature
            || next.TicketType != prior.TicketType
            || next.Branch != prior.Branch || next.Worktree != prior.Worktree || next.Remote != prior.Remote
            || next.CodexDelivery != prior.CodexDelivery || next.Schema != prior.Schema || next.Sequence != prior.Sequence || next.Created != prior.Created
            || next.ScopeHash != prior.ScopeHash || next.Policy != prior.Policy || next.Validate != prior.Validate
            || next.Base != prior.Base || next.Target != prior.Target || next.Workflow != prior.Workflow
            || next.Settings != prior.Settings || next.ContinuesRun != prior.ContinuesRun || next.PreviousRunFolder != prior.PreviousRunFolder
            || prior.ManualHandoff && !next.ManualHandoff
            || (prior.ConfirmedSettings is not null && next.ConfirmedSettings != prior.ConfirmedSettings)
            || (prior.Publisher is not null && next.Publisher != prior.Publisher)
            || (prior.Thread.HasValue && next.Thread != prior.Thread)
            || (prior.OriginalReviewer != Reviewer.Unknown && prior.OriginalReviewer != next.OriginalReviewer)
            || (prior.Review is { } previous && next.Review != previous && next.Review != (previous with { Restored = true })
                && !NewTicketAttempt(prior, next))
            || (prior.Pr is not null && next.Pr?.Number != prior.Pr.Number))
        {
            throw new FlowException("A run cannot change its identity, worktree, settings, original thread or PR.");
        }

        Save(next, true);
        return next;
    }

    private static bool NewTicketAttempt(Run prior, Run next) =>
        prior.Settings?.Reviewer is Reviewer chosen && chosen != prior.OriginalReviewer &&
        prior.Review is { Restored: true } last && !prior.Held && prior.ActiveTurn is null && prior.Dispatch is null &&
        next.Stage == Stage.Driving && next.Review is { Restored: false } scope &&
        scope.Prior == prior.OriginalReviewer && scope.Thread == prior.Thread && scope.Dispatch != last.Dispatch;

    public IDisposable ControlLock() => Acquire("runner/control.lock", true);

    private sealed record RunnerVisibility(bool Enabled);
    private string VisibilityFile => files.PathFor("runner-visibility.json");
    public bool RunnerEnabled() => LocalFiles.Optional<RunnerVisibility>(VisibilityFile)?.Enabled == true;
    public void SaveRunnerEnabled(bool enabled) => LocalFiles.Write(VisibilityFile, new RunnerVisibility(enabled));
    public IDisposable RunnerLease() => Acquire("runner/active.lock", false);
    public bool RunnerOwnsSlot()
    {
        // A fresh heartbeat may survive an abrupt exit. Require the exclusive
        // runner lease as well. Other I/O errors do not prove ownership.
        try
        {
            using var probe = File.Open(files.PathFor("runner/active.lock"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return false;
        }
        catch (IOException error) when ((error.HResult & 0xffff) == (OperatingSystem.IsWindows() ? 32 : 11))
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public Heartbeat? Heartbeat() => LocalFiles.Optional<Heartbeat>(files.PathFor("runner/status.json"));
    public void Beat(Heartbeat beat) => LocalFiles.Write(files.PathFor("runner/status.json"), beat);

    private void Save(Run run, bool replace)
    {
        LocalFiles.Write(FileFor(run.Id), run, replace);
        LocalFiles.Write(files.PathFor("runs/version"), Guid.NewGuid());
    }

    private FileStream Acquire(string name, bool retry)
    {
        var path = files.PathFor(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (retry && attempt < 100)
            {
                Thread.Sleep(15);
            }
            catch (IOException)
            {
                throw new FlowException(retry ? "Local run state is busy. Try again." : "A runner already owns this local execution slot.");
            }
        }
    }
}
