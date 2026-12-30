using System.Collections.Concurrent;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Boards.ReadBoard;

// One short-lived view per active project. Queue checks never consume this cache.
public sealed class ReadBoard(ITeamBoard board, TimeProvider clock)
{
    private sealed class Entry
    {
        public readonly SemaphoreSlim Gate = new(1);
        public BoardView View = new(null);
        public DateTimeOffset? LastAttempt;
    }
    private readonly ConcurrentDictionary<Scope, Entry> entries = new();

    public void Invalidate(Scope scope)
    {
        foreach (var key in entries.Keys.Where(k => k.Organization == scope.Organization && k.Project == scope.Project))
        {
            entries.TryRemove(key, out _);
        }
    }

    public async Task<BoardView> Handle(Workspace project, bool force, CancellationToken ct)
    {
        var scope = project.Map.Scope;
        var entry = entries.GetOrAdd(scope, _ => new());
        await entry.Gate.WaitAsync(ct);
        try
        {
            if (!force && clock.GetUtcNow() - entry.LastAttempt < TimeSpan.FromSeconds(25))
            {
                return entry.View;
            }

            try
            {
                entry.View = new(await board.Read(scope, ct));
            }
            catch (FlowException ex)
            {
                entry.View = new(entry.View.Snapshot, ex.Message);
            }
            entry.LastAttempt = clock.GetUtcNow();
            return entry.View;
        }
        finally
        {
            entry.Gate.Release();
        }
    }
}
