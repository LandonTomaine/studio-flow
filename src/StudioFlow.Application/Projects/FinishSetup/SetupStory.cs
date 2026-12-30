using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Boards.ReadBoard;

namespace StudioFlow.Application.Projects.FinishSetup;

// A local reference only. This does not create or queue a story, or decide whether it is deliverable.
public sealed class SetupStory(IProjects projects, ReadBoard board, TimeProvider clock)
{
    public async Task<Ticket?> Find(Workspace project, int id, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var view = await board.Handle(project, true, timeout.Token);
            var now = clock.GetUtcNow();
            if (!view.Connected || view.Snapshot is not { } snapshot || snapshot.At > now.AddSeconds(1) ||
                now - snapshot.At > TimeSpan.FromSeconds(30))
            {
                return null;
            }

            return view.Tickets.Where(t => t.Id == id).ToArray() is [var story] &&
                story.Type == "User Story" && CheckPosition.InScope(story, snapshot.Definition) ? story : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task Attach(SetupStatus state, string stamp, int? story, CancellationToken ct)
    {
        if (state.Stamp != stamp)
        {
            throw new FlowException("Check the latest setup before changing the link.");
        }

        var project = state.Project;
        if (story is int id && (id <= 0 || await Find(project, id, ct) is null))
        {
            throw new FlowException("Couldn’t verify that User Story. Check the ID and team board, or skip this link.");
        }

        projects.Update(project, project with { Tracking = new(story) });
    }
}
