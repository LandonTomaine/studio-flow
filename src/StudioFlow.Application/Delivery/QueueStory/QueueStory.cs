using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Boards.ReadBoard;
using StudioFlow.Application.Delivery.StoryHandoff;
using StudioFlow.Application.Features;
using StudioFlow.Application.Features.ReadFeature;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.CheckReadiness;

namespace StudioFlow.Application.Delivery.QueueStory;

public sealed class AuthorizeStory(CheckPosition position, CheckReadiness readiness, ReadFeature feature)
{
    public async Task<(Ticket Ticket, Target Target, BoardDefinition Board)> Verify(Workspace project, int? parent, int story,
        string name, CancellationToken ct, bool legacy = false, bool queue = false)
    {
        var ready = await readiness.Handle(project, name, ct, legacy);
        if (!ready.Ready)
        {
            throw new FlowException(ready.Message) { SetupStep = ready.SetupStep };
        }

        var result = await position.Handle(project, parent, story, ct, queue ? TicketUse.Queue : TicketUse.Delivery);
        if (!result.Allowed || result.Verified is null || result.Definition is null)
        {
            throw new FlowException(result.Message, result.Denied);
        }

        var item = result.Verified;
        if (parent is int featureId)
        {
            var checkpoint = await feature.Handle(project, featureId, ct);
            if (checkpoint.Files.Shared is null && !legacy && StorySelection.MissingCriteria(item) is string issue)
            {
                throw new FlowException(issue);
            }
            if (checkpoint.Files.Shared is null
                ? legacy || StorySelection.LinkedTarget(project, item, checkpoint.Files) != name
                : !checkpoint.ApprovedStory(story, name, Digest.Story(item)))
            {
                throw new FlowException(StorySelection.RefinementNeeded);
            }
        }
        else if (StorySelection.MissingCriteria(item) is string missing)
        {
            throw new FlowException(missing);
        }

        return (item, project.Map.Targets.Single(t => t.Name == name), result.Definition);
    }

    public async Task<Ticket> Recheck(Workspace p, Run run, CancellationToken ct)
    {
        var (item, target, board) = await Verify(p, run.Feature, run.Story, run.Target, ct, legacy: run.Policy is null);
        if (run.CodexDelivery && item.Column != "Build")
        {
            throw new FlowException($"The {item.Label} moved to {item.Column}. Verify the ticket and return it to Build before resuming.");
        }
        if (run.Policy is { } policy && (policy.Plan != target.Delivery || policy.Scope != p.Map.Scope || !policy.Matches(board)))
        {
            throw new FlowException("The board or required checks changed. Review the original ticket configuration.");
        }

        if (item.Type != run.TicketType || Digest.Story(item) != run.ScopeHash || target.Remote != run.Remote || target.Branch != run.Base
            || target.Workflow != run.Workflow || target.Validate != run.Validate)
        {
            throw new FlowException("The approved ticket or repo changed since queueing. Review the original run in Codex.");
        }

        return item;
    }
}

public sealed class QueueStory(AuthorizeStory authority, IRuns runs, TimeProvider clock,
    ConfigureQueue.ConfigureQueue settings, bool codexDelivery = true, IStoryUpdates? updates = null, ReadBoard? views = null)
{
    public async Task<Run> Handle(Workspace workspace, int? feature, int story, string targetName, CancellationToken ct,
        int expectedRevision, QueueSettings? ticketSettings = null, QueueSettings? expectedDefaults = null)
    {
        if (feature is null && !codexDelivery)
        {
            throw new FlowException("Standalone stories require Codex delivery.");
        }

        var choice = await settings.Resolve(ticketSettings, ct, expectedDefaults);
        var (ticket, target, board) = await authority.Verify(workspace, feature, story, targetName, ct, queue: codexDelivery);
        if (!codexDelivery && ticket.Type == "Bug")
        {
            throw new FlowException("Bugs require Codex delivery.");
        }

        if (expectedRevision <= 0 || expectedRevision != ticket.Rev)
        {
            throw new FlowException($"The {ticket.Label} changed. Refresh and review it before queueing.");
        }

        if (codexDelivery && ticket.Column != "Build")
        {
            if (runs.List().Any(r => r.Project == workspace.Key && r.Story == story && r.Stage != Stage.Closed && r.ContinuedIn is null))
            {
                throw new FlowException("This ticket already has a run. Check it before changing the board.");
            }
            await MoveToBuild(workspace, ticket, target, board, ct);
        }

        ct.ThrowIfCancellationRequested();
        var id = Guid.NewGuid();
        var now = clock.GetUtcNow();
        var branch = codexDelivery ? "" : $"studio-flow/{story}-{id.ToString("N")[..10]}";
        var request = new Run(id, workspace.Key, feature, story, ticket.Title, targetName, target.Remote,
            target.Branch, target.Workflow, target.Validate, Digest.Story(ticket), runs.PathFor(id), branch, now)
        {
            Settings = choice,
            TicketType = ticket.Type,
            Schema = 2,
            CodexDelivery = codexDelivery,
            Policy = new(target.Delivery!, workspace.Map.Scope, board.Id, board.Field, ticket.Column!)
        }
            .Note(now, "Queue", $"Manually queued in {(codexDelivery ? "Build" : ticket.Column)}. Awaiting the single execution slot.");
        runs.Add(request);
        return runs.Get(id);
    }

    private async Task MoveToBuild(Workspace workspace, Ticket ticket, Target target, BoardDefinition board, CancellationToken ct)
    {
        if (updates is null)
        {
            throw new FlowException("Build updates are unavailable for the selected board.");
        }

        string? problem = null;
        try
        {
            await updates.ToBuild(workspace.Map.Scope, new(board, ticket, clock.GetUtcNow()), ct);
        }
        catch (FlowException ex) when (!ex.Denied)
        {
            // The server might have committed before we lost the response. Never replay the write.
            problem = ex.Message;
        }
        finally
        {
            views?.Invalidate(workspace.Map.Scope);
        }

        var (current, repo, verified) = await authority.Verify(workspace, ticket.Parent, ticket.Id, target.Name, ct, queue: true);
        if (current.Column != "Build" || current.Rev != ticket.Rev + 1 || current.Type != ticket.Type ||
            Digest.Story(current) != Digest.Story(ticket) || verified.Id != board.Id || verified.Field != board.Field ||
            repo != target)
        {
            throw new FlowException($"Could not confirm this {ticket.Label} in Build. Refresh the board before queueing again. {problem}".Trim());
        }
    }
}
