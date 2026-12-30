using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Features.RecordApproval;

public sealed record ApprovalRequest(string Through, string Evidence, Dictionary<int, string> Stories,
    Dictionary<string, string> CaseHashes, string[]? Covered = null);

// Only invoked by the local CLI after an explicit human decision in Codex.
public sealed class RecordApproval(IFeatureFiles files, ITeamBoard board, TimeProvider clock, IRuns? runs = null,
    VerifyHandoff? handoff = null)
{
    public async Task<Checkpoint> Handle(Workspace project, int id, ApprovalRequest request, CancellationToken ct)
    {
        var state = files.Read(project, id);
        var old = state.Pending ?? state.Shared ?? Checkpoint.Start(project.Key, id);
        if (string.IsNullOrWhiteSpace(request.Evidence) || request.Evidence.Length > 500)
        {
            throw new FlowException("Record a short reference to the explicit human decision in Codex.");
        }

        if (old.Through is not null && Workflow.Index(request.Through) < Workflow.Index(old.Through))
        {
            throw new FlowException("A checkpoint cannot move backwards.");
        }

        var start = old.Through is null ? 0 : Workflow.Index(old.Through) + 1;
        var end = Workflow.Index(request.Through);
        string[] required = start > end ? [request.Through] : Workflow.Steps[start..(end + 1)].Select(x => x.Number).ToArray();
        string[] covered = request.Covered ?? [request.Through];
        if (!covered.SequenceEqual(required))
        {
            throw new FlowException($"Approval cannot skip steps. Confirm {string.Join(", ", required)} individually or record explicit coverage of that exact range.");
        }

        var live = new BoardView(await board.Read(project.Map.Scope, ct));
        if (live.Feature(id) is not { } parent)
        {
            throw new FlowException("Feature not found in the live team scope.");
        }

        if (ProjectMembership.TagIssue(project.Key, parent) is string conflict)
        {
            throw new FlowException(conflict);
        }

        var artifacts = new List<Artifact>();
        foreach (var (name, step) in Workflow.Required)
        {
            if (!Workflow.Reached(request.Through, step))
            {
                continue;
            }

            if (!state.Documents.TryGetValue(name, out var text) || string.IsNullOrWhiteSpace(text))
            {
                throw new FlowException($"Review {name} before recording {step}.");
            }

            var hash = Digest.Of(text);
            artifacts.Add(old.Artifacts.SingleOrDefault(x => x.Name == name && x.Hash == hash)
                ?? new Artifact(name, hash, null));
        }

        var stories = old.Stories.ToDictionary(s => s.Id);
        foreach (var (storyId, target) in request.Stories)
        {
            if (!Workflow.Reached(request.Through, "4.2") || project.Map.Targets.All(t => t.Name != target))
            {
                throw new FlowException("Link a reviewed story at refinement to a configured target.");
            }

            var story = live.Stories(id).SingleOrDefault(i => i.Id == storyId)
                ?? throw new FlowException($"Ticket {storyId} is not linked to Feature {id} in scope.");
            if (ProjectMembership.TagIssue(project.Key, story) is string issue)
            {
                throw new FlowException(issue);
            }

            if (string.IsNullOrWhiteSpace(story.Criteria))
            {
                throw new FlowException($"{story.Type} {storyId} needs acceptance criteria.");
            }

            stories[storyId] = new(storyId, target, Digest.Story(story));
        }
        var cases = old.Cases.Where(d => state.Cases.Any(c => c.Key == d.Key && c.Fingerprint == d.Fingerprint))
            .ToDictionary(c => c.Key);
        foreach (var (key, hash) in request.CaseHashes)
        {
            if (!Workflow.Reached(request.Through, "5.1") || !state.Cases.Any(c => c.Key == key && c.Fingerprint == hash
                && c.StoryId.HasValue && stories.ContainsKey(c.StoryId.Value)))
            {
                throw new FlowException($"The reviewed case {key} changed or was not found at 5.1.");
            }

            cases.TryAdd(key, new(key, hash, request.Evidence, null));
        }
        var checkpoint = new Checkpoint(1, project.Key, id,
            [.. old.History, .. covered.Select(step => new Approval(step, request.Evidence.Trim(), clock.GetUtcNow()))],
            artifacts.ToArray(), stories.Values.ToArray(), cases.Values.ToArray())
        {
            Deliveries = request.Through is "5.3" or "5.4"
                ? DeliveryReceipt.ForHandoff(project, id, live, stories.Values, old.Deliveries, runs?.List() ?? [], files)
                : []
        };
        checkpoint.Validate(project.Key, id);
        if (checkpoint.Deliveries.Any(d => d.Review is not null))
        {
            await (handoff ?? throw new FlowException("Current PR verification is unavailable.")).Handle(project, checkpoint, live, ct);
        }

        files.SavePending(project, checkpoint);
        return checkpoint;
    }
}
