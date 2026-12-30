using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.QueueStory;

// A browsing estimate based on cached board/checkpoint data; never authorizes a run.
public sealed class WorkItemQueuePreview(Workspace project, ProjectMembership membership, IFeatureFiles files)
{
    private readonly Dictionary<int, FeatureFiles?> checkpoints = [];

    public string? ApprovedTarget(Ticket item)
    {
        if (item.Parent is not int id)
        {
            return null;
        }

        if (!checkpoints.TryGetValue(id, out var checkpoint))
        {
            try
            {
                checkpoint = files.Read(project, id);
            }
            catch (FlowException)
            {
                checkpoint = null;
            }
            checkpoints[id] = checkpoint;
        }
        return checkpoint is null ? null : StorySelection.LinkedTarget(project, item, checkpoint);
    }

    public string? Reason(Ticket ticket, BoardView browsing, BoardView registeredView, DateTimeOffset now)
    {
        if (!browsing.Connected || !registeredView.Connected || browsing.Snapshot is not { } board)
        {
            return "Reconnect Azure DevOps to check this ticket.";
        }

        if (registeredView.Snapshot is not { } registered || !CheckPosition.InScope(ticket, registered.Definition))
        {
            return "This item is outside the area or iteration in Project Setup.";
        }

        var parent = ticket.Parent is int id ? registeredView.Feature(id) : null;
        if (ticket.Parent.HasValue && parent is null)
        {
            return "This ticket's Feature is outside the project's board scope.";
        }

        if (membership.Issue(project, ticket, registered.Definition, parent) is string issue)
        {
            return issue;
        }

        var check = CheckPosition.Evaluate(project.Map.Scope, ticket.Parent, ticket.Id,
            new Position(board.Definition, ticket, board.At), now, TicketUse.Queue);
        if (!check.Allowed)
        {
            return check.Message;
        }

        if (ticket.Parent is not null)
        {
            return ApprovedTarget(ticket) is null ? StorySelection.MissingCriteria(ticket) ?? StorySelection.RefinementNeeded : null;
        }

        if (StorySelection.MissingCriteria(ticket) is string criteria)
        {
            return criteria;
        }

        return project.Map.Targets.Length == 0 ? "Add a code repo in Project Setup before starting." : null;
    }
}

internal static class StorySelection
{
    internal const string RefinementNeeded = "Review this ticket and its repo in Feature refinement before starting.";

    internal static string? LinkedTarget(Workspace project, Ticket item, FeatureFiles files)
    {
        // A developer can select an existing Azure ticket directly when its target is unambiguous.
        if (files is { Shared: null, Pending: null })
        {
            return project.Map.Targets is [var only] && MissingCriteria(item) is null ? only.Name : null;
        }

        var target = files.ReviewedTarget(item.Id, Digest.Story(item));
        return project.Map.Targets.Any(t => t.Name == target) ? target : null;
    }

    private static readonly Regex Markup = new("""<!--.*?-->|</?[a-zA-Z](?:[^<>"']|"[^"]*"|'[^']*')*>""",
        RegexOptions.Singleline | RegexOptions.NonBacktracking);

    internal static string? MissingCriteria(Ticket ticket)
    {
        // Azure's rich-text editor leaves wrappers and nonbreaking spaces after clearing a field.
        var text = WebUtility.HtmlDecode(Markup.Replace(ticket.Criteria ?? "", ""));
        return text.Any(c => !char.IsWhiteSpace(c) && char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.Control))
            ? null : $"Add acceptance criteria to this {ticket.Label} in Azure DevOps before starting.";
    }
}
