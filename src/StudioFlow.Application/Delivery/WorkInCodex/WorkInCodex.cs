using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Boards.ReadBoard;
using StudioFlow.Application.Delivery.QueueStory;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.RegisterProject;

namespace StudioFlow.Application.Delivery.WorkInCodex;

public sealed record StoryDraft(string Project, int? Feature, int Story, string Target)
{
    public string Type { get; init; } = "User Story";
    public bool AcceptanceCases { get; init; }
    private string Ticket => (Feature is int id ? $"Feature #{id}" : "Standalone") + $", {Type} #{Story}";
    public string Prompt => AcceptanceCases
        ? $"$acceptance-cases Studio Flow project '{Project}', {Ticket}. Discuss coverage with me before making any changes."
        : $"$deliver-ticket Interactive mode for Studio Flow project '{Project}', {Ticket}, target '{Target}'.";
}

// Preparing a conversation needs a current, scoped ticket, even when there is no delivery yet.
public sealed class PrepareCases(CheckPosition position)
{
    public async Task<StoryDraft> Handle(Workspace project, int? feature, int story, int revision, CancellationToken ct)
    {
        var check = await position.Handle(project, feature, story, ct, TicketUse.AcceptanceCases);
        if (!check.Allowed || check.Verified is not { } item)
        {
            throw new FlowException(check.Message, check.Denied);
        }
        if (revision <= 0 || item.Rev != revision)
        {
            throw new FlowException("Refresh the ticket before preparing QA cases.");
        }

        return new(RegisterProject.ValidKey(project.Key), feature, item.Id, "") { Type = item.Type, AcceptanceCases = true };
    }
}

public sealed record DraftResult(Guid? ExistingRun, StoryDraft? Draft);

public sealed class WorkInCodex(AuthorizeStory authority, ReadBoard board, IRuns runs, TimeProvider clock)
{
    public async Task<DraftResult> Handle(Workspace project, int? feature, int story, int revision, string target, CancellationToken ct)
    {
        Run? Existing() => runs.List().LastOrDefault(r => r.Project == project.Key && r.Story == story);
        if (Existing() is { } known)
        {
            return new(known.Id, null);
        }

        var live = await board.Handle(project, true, ct);
        if (!live.Connected || live.Snapshot is not { } snapshot ||
            live.Tickets.SingleOrDefault(s => s.Id == story) is not { } child ||
            !child.Deliverable || child.Parent != feature || child.Rev != revision ||
            feature is int parentId && (live.Feature(parentId) is not { } parent ||
                !CheckPosition.InScope(parent, snapshot.Definition)))
        {
            throw new FlowException("Refresh Work items and check the ticket on the selected team board.");
        }

        if (ProjectMembership.TagIssue(project.Key, child) is string issue)
        {
            throw new FlowException(issue);
        }

        if (feature is int id && ProjectMembership.TagIssue(project.Key, live.Feature(id)!) is string conflict)
        {
            throw new FlowException(conflict);
        }

        var (ticket, approved, definition) = await authority.Verify(project, feature, story, target, ct, queue: true);
        var now = clock.GetUtcNow();
        if (ticket.Rev != revision || Digest.Story(ticket) != Digest.Story(child) || definition.Id != snapshot.Definition.Id ||
            definition.Field != snapshot.Definition.Field || snapshot.At > now.AddSeconds(1) || now - snapshot.At > TimeSpan.FromSeconds(30) ||
            !CheckPosition.InScope(child, definition))
        {
            throw new FlowException("The ticket or team board changed. Refresh before preparing the text.");
        }

        if (Existing() is { } started)
        {
            return new(started.Id, null);
        }

        var draft = new StoryDraft(RegisterProject.ValidKey(project.Key), feature, ticket.Id, RegisterProject.ValidKey(approved.Name))
        {
            Type = ticket.Type
        };
        return new(null, draft);
    }
}
