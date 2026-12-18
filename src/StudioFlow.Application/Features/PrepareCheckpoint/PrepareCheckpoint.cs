using StudioFlow.Application.Boards;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Features.PrepareCheckpoint;

// Codex does the external publication and Git writes. This slice only verifies
// receipts and stages an approved, portable file in the designated Home Repo.
public sealed class PrepareCheckpoint(IFeatureFiles files, ITeamBoard board, ICheckout git, VerifyHandoff? handoff = null)
{
    public async Task<Checkpoint> Handle(Workspace project, int id, Dictionary<string, int> caseIds, CancellationToken ct)
    {
        var state = files.Read(project, id);
        var checkpoint = state.Pending ?? throw new FlowException("No local approval awaits publication.");
        if (await git.Origin(project.Home, ct) != project.Map.HomeRemote || await git.Branch(project.Home, ct) != project.Map.Trunk)
        {
            throw new FlowException($"Check out the configured Home Repo trunk {project.Map.Trunk} first.");
        }

        void Pending(string? key = null)
        {
            if (!checkpoint.Cases.Any(c => c.PublishedId.HasValue && (key is null || c.Key == key)))
            {
                return;
            }

            var pending = checkpoint.Cases.Select(c => key is null || key == c.Key ? c with { VerificationPending = true } : c);
            files.SavePending(project, checkpoint with { Cases = pending.ToArray() });
        }

        BoardView live;
        try
        {
            live = new BoardView(await board.Read(project.Map.Scope, ct));
        }
        catch (FlowException ex) when (checkpoint.Cases.Length > 0)
        {
            Pending();
            throw new FlowException($"Approved · publication pending. Cannot verify case links. {ex.Message}");
        }
        var feature = live.Feature(id) ?? throw new FlowException($"Feature {id} is missing from the live scope.");
        if (ProjectMembership.TagIssue(project.Key, feature) is string conflict)
        {
            throw new FlowException(conflict);
        }

        var docs = checkpoint.Artifacts.Where(x => x.Name != Workflow.StoryDraft).ToArray();
        var cases = checkpoint.Cases.ToArray();
        if (caseIds.Keys.Any(k => !cases.Any(c => c.Key == k)))
        {
            throw new FlowException("A case publication was supplied without a matching approval.");
        }

        for (var i = 0; i < docs.Length; i++)
        {
            var doc = docs[i];
            if (!state.Documents.TryGetValue(doc.Name, out var text) || Digest.Of(text) != doc.Hash)
            {
                throw new FlowException($"{doc.Name} has changed. Review it again before sharing.");
            }

            var matching = feature.Attachments.Where(a => a.Name == doc.Name || a.Url == doc.Published);
            var confirmed = false;
            foreach (var candidate in matching.OrderByDescending(x => x.Url == doc.Published))
            {
                if (await board.AttachmentHash(project.Map.Scope, candidate, ct) != doc.Hash)
                {
                    continue;
                }

                docs[i] = doc with { Published = candidate.Url };
                confirmed = true;
                break;
            }
            if (!confirmed)
            {
                throw new FlowException($"Approved · publication pending. Codex must attach the approved {doc.Name} to Feature {id}.");
            }
        }
        var stories = live.Stories(id);
        foreach (var ticket in checkpoint.Stories)
        {
            if (!stories.Any(s => s.Id == ticket.Id && Digest.Story(s) == ticket.ScopeHash &&
                ProjectMembership.TagIssue(project.Key, s) is null))
            {
                Pending();
                throw new FlowException($"Review the current scope of story {ticket.Id} before publishing.");
            }
        }

        if (checkpoint.Deliveries.Any(r => !r.Matches(live, id)))
        {
            throw new FlowException("The tested PR changed or its story link is missing. Verify the current revision before sharing.");
        }

        for (var i = 0; i < cases.Length; i++)
        {
            var decision = cases[i];
            var draft = state.Cases.SingleOrDefault(c => c.Key == decision.Key && c.Fingerprint == decision.Fingerprint)
                ?? throw new FlowException($"Case {decision.Key} changed. Review it again.");
            int caseId = decision.PublishedId ?? caseIds.GetValueOrDefault(decision.Key);
            if (caseIds.TryGetValue(decision.Key, out var supplied) && supplied != caseId)
            {
                throw new FlowException($"Case {decision.Key} already has a recorded ID. Check that case before replacing a receipt.");
            }

            try
            {
                if (caseId <= 0 || (draft.ExistingId.HasValue && draft.ExistingId != caseId)
                    || !stories.Any(s => s.Id == draft.StoryId && checkpoint.Stories.Any(x => x.Id == s.Id) && s.Tests.Contains(caseId))
                    || !await board.VerifyCase(project.Map.Scope, caseId, draft, ct))
                {
                    throw new FlowException($"Verify the exact approved case {decision.Key} and its link to story {draft.StoryId}.");
                }
            }
            catch (FlowException ex)
            {
                Pending(decision.Key);
                throw new FlowException($"Approved · publication pending. {ex.Message}");
            }
            cases[i] = decision with { PublishedId = caseId, VerificationPending = false };
        }
        if (cases.DistinctBy(d => d.PublishedId).Count() != cases.Length)
        {
            throw new FlowException("Each reviewed case needs its own published ID.");
        }

        var ready = (checkpoint with { Artifacts = docs, Cases = cases }).Validate(project.Key, id);
        if (ready.Deliveries.Any(d => d.Review is not null))
        {
            await (handoff ?? throw new FlowException("Current PR verification is unavailable.")).Handle(project, ready, live, ct);
        }

        files.Prepare(project, ready);
        return ready;
    }
}
