using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Boards.CheckPosition;

public sealed record Eligibility(bool Allowed, string Message, Ticket? Verified = null, BoardDefinition? Definition = null, bool Denied = false);

public sealed class CheckPosition(ITeamBoard board, TimeProvider clock, IProjects projects, IFeatureFiles files)
{
    public static Eligibility Evaluate(Scope scope, int? feature, int story, Position position, DateTimeOffset now)
    {
        var (definition, item, at, stale) = position;
        if (stale || at > now.AddSeconds(1) || now - at > TimeSpan.FromSeconds(30))
        {
            return new(false, "The board position is stale. Check the live board again.");
        }

        if (definition.Id == Guid.Empty || string.IsNullOrWhiteSpace(definition.Field))
        {
            return new(false, "Cannot verify the configured board's column field.");
        }

        if (item.Id != story || item.Parent != feature || !item.Deliverable)
        {
            return new(false, feature is null ? "Choose a standalone User Story or Bug. Open linked tickets from their Feature." : "Select a linked User Story or Bug for this Feature.");
        }

        if (!InScope(item, definition))
        {
            return new(false, "The ticket is outside the selected team area or iteration.");
        }

        if (item.Type == "Bug" && !definition.Columns.Any(c => !string.IsNullOrWhiteSpace(c.BugState)))
        {
            return new(false, "This board doesn’t track Bugs. Check the team’s Bug settings in Azure DevOps.");
        }

        if (string.IsNullOrWhiteSpace(item.Column))
        {
            return new(false, "Azure DevOps did not return a team board column.");
        }

        var matches = definition.Columns.Where(x => x.Name == item.Column).ToArray();
        if (matches.Length != 1 || matches[0].Id == Guid.Empty || string.IsNullOrWhiteSpace(matches[0].StateFor(item.Type))
            || matches[0].StateFor(item.Type) != item.State)
        {
            return new(false, $"Cannot verify {item.Column} against the board's {item.Type} state mapping ({item.State}).");
        }

        var column = matches[0];
        if (column.Name is "Build" or "Validate")
        {
            return new(true, column.Name, item, definition);
        }

        if (column.Name == "Sign-off" || (column.Name == "Sign Off" && scope.SignOffColumnId == column.Id))
        {
            return new(true, $"{column.Name} · deliberate rework only", item, definition);
        }

        if (column.Name == "Sign Off")
        {
            return new(false, $"Map the Sign Off column ({column.Id}) explicitly to Sign-off.");
        }

        return new(false, $"Currently in {item.Column}. Start in Build or Validate. Use Sign-off for rework.");
    }

    public static bool InScope(Ticket item, BoardDefinition board) =>
        (string.Equals(item.Area, board.Area, StringComparison.OrdinalIgnoreCase)
            || (board.IncludeChildren && item.Area.StartsWith(board.Area + "\\", StringComparison.OrdinalIgnoreCase)))
        && (board.Iteration == "*" || string.Equals(item.Iteration, board.Iteration, StringComparison.OrdinalIgnoreCase));

    public async Task<Eligibility> Handle(Workspace project, int? feature, int story, CancellationToken ct)
    {
        try
        {
            var scope = project.Map.Scope;
            var position = await board.Position(scope, story, ct);
            Ticket? featureItem = null;
            if (feature is int id)
            {
                var parent = await board.Position(scope, id, ct);
                var now = clock.GetUtcNow();
                if (parent.Stale || parent.Observed > now.AddSeconds(1) || now - parent.Observed > TimeSpan.FromSeconds(30) ||
                    parent.Story.Id != id || parent.Story.Type != "Feature" || parent.Board.Field != position.Board.Field ||
                    position.Board.Id != parent.Board.Id || !InScope(parent.Story, position.Board))
                {
                    return new(false, "Check the parent Feature on the selected team board.");
                }

                featureItem = parent.Story;
            }
            var membership = new ProjectMembership(projects.List(), files);
            if (membership.Issue(project, position.Story, position.Board, featureItem) is string problem)
            {
                return new(false, problem);
            }

            return Evaluate(scope, feature, story, position, clock.GetUtcNow());
        }
        catch (FlowException error)
        {
            return new(false, $"Position unavailable. {error.Message}", Denied: error.Denied);
        }
    }
}
