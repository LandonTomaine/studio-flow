using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Features.ReadFeature;

public sealed record FeatureView(int Id, FeatureFiles Files, GitProof Git, Step Step, string Status,
    bool Shared, bool Changed, string? VerifiedThrough)
{
    // A local draft is visible work, not an approval or a shared checkpoint.
    public Step? LocalDraftReview => new[] { ("3.1", "TDD.md"), ("2.2", "PRD.md") }
        .Where(draft => Workflow.Index(draft.Item1) > Workflow.Index(Step.Number)
            && Files.Documents.TryGetValue(draft.Item2, out var text) && !string.IsNullOrWhiteSpace(text))
        .Select(draft => Workflow.Steps[Workflow.Index(draft.Item1)])
        .FirstOrDefault();

    // The explicit local resume marker is a navigation hint, never approval evidence.
    public Step? LocalResume
    {
        get
        {
            const string prefix = "Resume at ";
            if (Files.Activity is not string note || !note.StartsWith(prefix, StringComparison.Ordinal))
            {
                return null;
            }

            var colon = note.IndexOf(':', prefix.Length);
            if (colon < 0 || string.IsNullOrWhiteSpace(note[(colon + 1)..]))
            {
                return null;
            }

            var number = note[prefix.Length..colon];
            return Workflow.Steps.FirstOrDefault(step => step.Number == number
                && Workflow.Index(step.Number) > Workflow.Index(Step.Number));
        }
    }

    public bool Verified(string step) => Workflow.Reached(VerifiedThrough, step);
    public bool ApprovedStory(int story, string target, string hash) =>
        Shared && !Changed && Files.Pending is null && Verified("4.2")
        && Files.Shared!.RefinedTarget(story, hash) == target;
    public CaseDecision? Decision(CaseDraft draft) => (Files.Pending ?? Files.Shared)?.Cases
        .FirstOrDefault(d => d.Key == draft.Key && d.Fingerprint == draft.Fingerprint);
}

public sealed class ReadFeature(IFeatureFiles files)
{
    public async Task<FeatureView> Handle(Workspace project, int id, CancellationToken ct)
    {
        var data = files.Read(project, id);
        var proof = data.Shared is null ? new GitProof(null, false) : await files.Inspect(project, data.Shared, ct);
        return Describe(id, data, proof);
    }

    public static FeatureView Describe(int id, FeatureFiles data, GitProof proof)
    {
        var approved = data.Pending ?? data.Shared;
        bool changed = approved?.Artifacts.Any(a => a.Name != Workflow.StoryDraft
                && (!data.Documents.TryGetValue(a.Name, out var text) || Digest.Of(text) != a.Hash)) == true
            || approved?.Cases.Any(d => !data.Cases.Any(c => c.Key == d.Key && c.Fingerprint == d.Fingerprint)) == true;
        bool shared = data.Shared is { PublicationPending: false } && proof.OnTrunk && proof.Revision is not null;
        var through = shared ? data.Shared!.Through : null;
        var step = Workflow.Current(through);
        string status = (approved, data.Pending, shared, changed) switch
        {
            (null, _, _, _) => "Awaiting intake confirmation in Codex",
            (_, _, _, true) => "Draft changed · review required",
            ({ PublicationPending: true }, _, _, _) => "Approved · publication pending",
            (_, not null, _, _) => "Approved · prepare checkpoint",
            (_, _, false, _) when proof.Problem is not null => "Check shared checkpoint evidence",
            (_, _, false, _) when proof.Revision is null => "Approved · local commit pending",
            (_, _, false, _) => "Committed · shared push pending",
            _ when through == "5.4" => "Open PR handoff verified",
            _ => "Shared · awaiting the next decision"
        };
        return new(id, data, proof, step, status, shared, changed, through);
    }
}
