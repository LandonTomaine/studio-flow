using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery.StoryHandoff;
using StudioFlow.Application.Projects;

namespace StudioFlow.Tests.Fixtures;

public sealed class MemoryStoryUpdates(Pilot pilot) : IStoryUpdates
{
    public List<(string Marker, string Message, string Link)> Comments { get; } = [];
    public int Moves { get; private set; }
    public bool Deny;
    public bool IgnoreMove;
    public Action? BeforeWrite;
    public Action? AfterWrite;

    private void Check(Scope scope, int id, int rev)
    {
        BeforeWrite?.Invoke();
        if (Deny || scope != Pilot.Scope || pilot.Story.Id != id || pilot.Story.Rev != rev)
        {
            throw new FlowException("Compare and swap rejected the write.", denied: true);
        }
    }

    public Task<bool> HasComment(Scope scope, int story, string marker, CancellationToken ct) =>
        Task.FromResult(Comments.Any(c => c.Marker == marker));

    public Task Comment(Scope scope, int story, int rev, string marker, string message, string link, CancellationToken ct)
    {
        Check(scope, story, rev);
        Comments.Add((marker, message, link));
        pilot.Story = pilot.Story with { Rev = rev + 1 };
        AfterWrite?.Invoke();
        return Task.CompletedTask;
    }

    public Task ToBuild(Scope scope, Position current, CancellationToken ct)
    {
        Check(scope, current.Story.Id, current.Story.Rev);
        Moves++;
        if (!IgnoreMove)
        {
            pilot.Story = pilot.Story with
            {
                Rev = pilot.Story.Rev + 1,
                Column = "Build",
                State = current.Board.Columns.Single(c => c.Name == "Build").StateFor(pilot.Story.Type)!
            };
        }
        AfterWrite?.Invoke();
        return Task.CompletedTask;
    }

    public Task ToValidate(Scope scope, Position current, CancellationToken ct)
    {
        Check(scope, current.Story.Id, current.Story.Rev);
        if (pilot.Story.Column != "Build")
        {
            throw new FlowException("Unexpected column.");
        }

        Moves++;
        if (!IgnoreMove)
        {
            pilot.Story = pilot.Story with { Rev = pilot.Story.Rev + 1, Column = "Validate" };
        }

        AfterWrite?.Invoke();
        return Task.CompletedTask;
    }
}
