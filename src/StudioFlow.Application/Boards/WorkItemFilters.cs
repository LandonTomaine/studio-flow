using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Boards;

public static class WorkItemFilters
{
    public static string Status(string? value) => value is "closed" or "all" ? value : "open";

    public static bool Closed(Ticket item, BoardDefinition? board) =>
        item.State.Equals("Closed", StringComparison.OrdinalIgnoreCase) ||
        item.State.Equals("Done", StringComparison.OrdinalIgnoreCase) ||
        item.State.Equals("Completed", StringComparison.OrdinalIgnoreCase) ||
        item.State.Equals("Removed", StringComparison.OrdinalIgnoreCase) ||
        board?.Columns.Any(c => c.IsTerminal && c.Name == item.Column) == true;

    public static string[] Areas(BoardDefinition? board, Scope scope) =>
        [.. (board?.TeamAreas ?? []).Append(scope.Area).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    public static string[] Iterations(BoardDefinition? board, Scope scope) =>
        ["*", .. (board?.TeamIterations ?? []).Append(board?.Iteration ?? scope.Iteration)
            .Where(i => i is not ("*" or "@current")).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    public static Scope Browse(Scope scope, BoardDefinition? board, string? area, string? iteration) =>
        board is null ? scope : scope with
        {
            Area = Match(Areas(board, scope), area) ?? scope.Area,
            Iteration = Match(Iterations(board, scope), iteration) ?? scope.Iteration
        };

    private static string? Match(string[] options, string? selected) =>
        options.FirstOrDefault(x => string.Equals(x, selected, StringComparison.OrdinalIgnoreCase));
}
