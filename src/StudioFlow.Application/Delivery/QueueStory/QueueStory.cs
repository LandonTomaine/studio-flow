using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Features;
using StudioFlow.Application.Features.ReadFeature;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.CheckReadiness;

namespace StudioFlow.Application.Delivery.QueueStory;

public sealed class AuthorizeStory(CheckPosition position, CheckReadiness readiness, ReadFeature feature)
{
    public async Task<(Ticket Ticket, Target Target, BoardDefinition Board)> Verify(Workspace project, int? parent, int story,
        string name, CancellationToken ct, bool legacy = false)
    {
        var ready = await readiness.Handle(project, name, ct, legacy);
        if (!ready.Ready)
        {
            throw new FlowException(ready.Message) { SetupStep = ready.SetupStep };
        }

        var result = await position.Handle(project, parent, story, ct);
        if (!result.Allowed || result.Verified is null || result.Definition is null)
        {
            throw new FlowException(result.Message, result.Denied);
        }

        var item = result.Verified;
        if (parent is int featureId)
        {
            var checkpoint = await feature.Handle(project, featureId, ct);
            if (!checkpoint.ApprovedStory(story, name, Digest.Story(item)))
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
    ConfigureQueue.ConfigureQueue settings, bool codexDelivery = true)
{
    public async Task<Run> Handle(Workspace workspace, int? feature, int story, string targetName, CancellationToken ct,
        int expectedRevision, QueueSettings? ticketSettings = null, QueueSettings? expectedDefaults = null)
    {
        if (feature is null && !codexDelivery)
        {
            throw new FlowException("Standalone stories require Codex delivery.");
        }

        var choice = await settings.Resolve(ticketSettings, ct, expectedDefaults);
        var (ticket, target, board) = await authority.Verify(workspace, feature, story, targetName, ct);
        if (!codexDelivery && ticket.Type == "Bug")
        {
            throw new FlowException("Bugs require Codex delivery.");
        }

        if (expectedRevision <= 0 || expectedRevision != ticket.Rev)
        {
            throw new FlowException($"The {ticket.Label} changed. Refresh and review it before queueing.");
        }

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
            .Note(now, "Queue", $"Manually queued in {ticket.Column}. Awaiting the single execution slot.");
        runs.Add(request);
        return runs.Get(id);
    }
}
