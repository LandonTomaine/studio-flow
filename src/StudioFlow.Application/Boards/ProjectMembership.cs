using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Boards;

// Tags or a reviewed ticket distinguish projects that share a board.
public sealed class ProjectMembership(IReadOnlyList<Workspace> projects, IFeatureFiles files)
{
    // One instance per board view or operation. Don't read a second project's
    // entire documentation tree, or reread its checkpoint for every sibling.
    private readonly Dictionary<(string Project, int Feature), Checkpoint?> claims = [];

    public static string? TagIssue(string key, Ticket item)
    {
        var tags = ProjectTags(item);
        if (tags.Length > 1)
        {
            return "Conflicting project tags. Keep one studio: tag in Azure DevOps.";
        }

        if (tags.Length == 1 && !Same(tags[0], $"studio:{key}"))
        {
            return "Tagged for a different project. Check the studio: tag in Azure DevOps.";
        }

        return null;
    }

    public string? Issue(Workspace project, Ticket item, BoardDefinition board, Ticket? parent = null)
    {
        if (TagIssue(project.Key, item) is string issue)
        {
            return issue;
        }

        if (parent is not null && TagIssue(project.Key, parent) is string conflict)
        {
            return conflict;
        }

        if (!item.Deliverable || ProjectTags(item).Length > 0 || parent is not null && ProjectTags(parent).Length > 0)
        {
            return null;
        }

        var unassigned = $"Unassigned. To use this project, add studio:{project.Key} in Azure DevOps.";
        if (project.Map.Scope.RequireProjectTag)
        {
            return unassigned;
        }

        var others = projects.Where(other => other.Key != project.Key && Covers(other.Map.Scope, project.Map.Scope, item, board)).ToArray();
        if (others.Length == 0)
        {
            return null;
        }
        if (item.Parent is not int id)
        {
            return unassigned;
        }

        var hash = Digest.Story(item);
        bool Reviewed(Workspace candidate)
        {
            if (!claims.TryGetValue((candidate.Key, id), out var approval))
            {
                claims[(candidate.Key, id)] = approval = files.Shared(candidate, id);
            }
            return approval?.RefinedTarget(item.Id, hash) is not null;
        }

        try
        {
            // One Home path can hold only one checkpoint for this Feature.
            if (others.Any(other => other.Home != project.Home && Reviewed(other)))
            {
                return $"Also approved in another project. To use this project, add studio:{project.Key} in Azure DevOps.";
            }
            return Reviewed(project) ? null : unassigned;
        }
        catch (FlowException)
        {
            return "Check the projects' Feature checkpoints or add one studio: tag in Azure DevOps.";
        }
    }

    private static string[] ProjectTags(Ticket item) => (item.Tags ?? "")
        .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Where(tag => tag.StartsWith("studio:", StringComparison.OrdinalIgnoreCase)).ToArray();

    private static bool Covers(Scope other, Scope here, Ticket item, BoardDefinition board) =>
        Same(other.Organization, here.Organization) && Same(other.Project, here.Project) &&
        Same(other.Team, here.Team) && Same(other.Board, here.Board) &&
        (Same(other.Area, item.Area) || item.Area.StartsWith(other.Area + "\\", StringComparison.OrdinalIgnoreCase)
            && (board.AreasWithChildren is null || board.AreasWithChildren.Any(a => Same(a, other.Area)))) &&
        (other.Iteration == "*" || Same(other.Iteration, item.Iteration) ||
            other.Iteration == "@current" && (board.CurrentIteration is null || Same(board.CurrentIteration, item.Iteration)));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
