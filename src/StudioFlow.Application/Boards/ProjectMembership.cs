using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Boards;

// A board is a browsing boundary, not an assignment. A linked ticket also needs
// the project's approved refinement checkpoint before any work can start.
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

        var others = projects.Where(other => other.Key != project.Key && Covers(other.Map.Scope, project.Map.Scope, item, board));
        if (item.Parent is int id)
        {
            foreach (var other in others)
            {
                // One Home path can hold only one checkpoint for this Feature.
                if (other.Home == project.Home)
                {
                    continue;
                }

                if (!claims.TryGetValue((other.Key, id), out var approval))
                {
                    try
                    {
                        claims[(other.Key, id)] = approval = files.Shared(other, id);
                    }
                    catch (FlowException)
                    {
                        return "Check the other project’s Feature or add one studio: tag in Azure DevOps.";
                    }
                }
                if (approval is { PublicationPending: false } && Workflow.Reached(approval.Through, "4.2") &&
                    approval.Stories.Any(s => s.Id == item.Id && s.ScopeHash == Digest.Story(item)))
                {
                    return $"Also approved in another project. To use this project, add studio:{project.Key} in Azure DevOps.";
                }
            }
            return null;
        }
        if (project.Map.Scope.RequireProjectTag || others.Any())
        {
            return $"Unassigned. To use this project, add studio:{project.Key} in Azure DevOps.";
        }

        return null;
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
