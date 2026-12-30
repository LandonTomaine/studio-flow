using System.Security.Cryptography;
using System.Text;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Features;

public sealed record Approval(string Through, string Evidence, DateTimeOffset At);
public sealed record Artifact(string Name, string Hash, string? Published);
// Azure DevOps owns the story. The hash pins the approved scope without copying its text or
// invalidating approval for unrelated revisions (for example, a linked test case).
public sealed record ReviewedStory(int Id, string Target, string ScopeHash);
public sealed record CaseDraft(string Key, string Title, string Steps, string Expected, int? ExistingId = null, int? StoryId = null)
{
    public string Fingerprint => Digest.Of(Key, Title, Steps, Expected, ExistingId?.ToString() ?? "", StoryId?.ToString() ?? "");
}
public sealed record CaseDecision(string Key, string Fingerprint, string Evidence, int? PublishedId)
{
    // Keep the last known ID for a safe retry. A failed read is not evidence
    // that another test case should be created.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool VerificationPending { get; init; }
}
public sealed record Checkpoint(int Schema, string Project, int Feature, Approval[] History,
    Artifact[] Artifacts, ReviewedStory[] Stories, CaseDecision[] Cases)
{
    public DeliveryReceipt[] Deliveries { get; init; } = [];
    public string? Through => History.LastOrDefault()?.Through;
    public bool PublicationPending => Artifacts.Any(x => x.Name != Workflow.StoryDraft && x.Published is null)
        || Cases.Any(x => x.PublishedId is null || x.VerificationPending);

    public string? RefinedTarget(int story, string scopeHash) => !PublicationPending && Workflow.Reached(Through, "4.2")
        ? Stories.FirstOrDefault(s => s.Id == story && s.ScopeHash == scopeHash)?.Target : null;

    public static Checkpoint Start(string key, int id) => new(1, key, id, [], [], [], []);

    public Checkpoint Validate(string key, int feature)
    {
        if (Schema != 1 || feature <= 0 || Feature != feature || Project != key || History is not { Length: > 0 }
            || Artifacts is null || Stories is null || Cases is null)
        {
            throw new FlowException("Invalid checkpoint schema, project or Feature.");
        }

        var previous = -1;
        foreach (var h in History)
        {
            if (h is null || string.IsNullOrWhiteSpace(h.Evidence) || h.At == default || Workflow.Index(h.Through) < previous || Workflow.Index(h.Through) > previous + 1)
            {
                throw new FlowException("Checkpoint is missing approval evidence or has skipped or out-of-order steps.");
            }

            previous = Workflow.Index(h.Through);
        }
        if (Artifacts.Any(x => x is null || (x.Name != Workflow.StoryDraft && !Workflow.Required.ContainsKey(x.Name)) || !Digest.Valid(x.Hash)
            || (x.Published is not null && !IsAzure(x.Published))) || Artifacts.DistinctBy(x => x.Name).Count() != Artifacts.Length
            || Workflow.Required.Any(x => Workflow.Reached(Through, x.Value) && !Artifacts.Any(a => a.Name == x.Key)))
        {
            throw new FlowException("Missing or invalid approved document reference.");
        }

        if (Stories.Any(x => x is null || x.Id <= 0 || string.IsNullOrWhiteSpace(x.Target) || !Digest.Valid(x.ScopeHash))
            || Stories.DistinctBy(x => x.Id).Count() != Stories.Length || (Workflow.Reached(Through, "4.2") && Stories.Length == 0))
        {
            throw new FlowException("The approved story and target are required at refinement.");
        }

        if (Cases.Any(x => x is null || string.IsNullOrWhiteSpace(x.Key) || string.IsNullOrWhiteSpace(x.Evidence)
            || !Digest.Valid(x.Fingerprint) || x.PublishedId <= 0) || Cases.DistinctBy(x => x.Key).Count() != Cases.Length)
        {
            throw new FlowException("Invalid acceptance case evidence.");
        }

        if (Deliveries is null || Deliveries.Any(d => d is null || d.Story < 1 || d.PullRequest < 1
                || string.IsNullOrWhiteSpace(d.Repository) || string.IsNullOrWhiteSpace(d.Command)
                || d.Revision is not { Length: 40 or 64 } || !d.Revision.All(char.IsAsciiHexDigit)
                || d.Review is { } r && (!Digest.Valid(r.DemoHash) || string.IsNullOrWhiteSpace(r.Branch)
                    || string.IsNullOrWhiteSpace(r.Base) || r.Board == Guid.Empty || string.IsNullOrWhiteSpace(r.Field) || r.Plan is null)
                || d.TestedAt == default || !Stories.Any(s => s.Id == d.Story))
            || Deliveries.DistinctBy(d => d.Story).Count() != Deliveries.Length
            || Workflow.Reached(Through, "5.4") && Deliveries.Length != Stories.Length)
        {
            throw new FlowException("The PR handoff needs a tested revision for each reviewed story.");
        }

        return this;
    }

    private static bool IsAzure(string link) => Uri.TryCreate(link, UriKind.Absolute, out var u)
        && u.Scheme == "https" && u.Host == "dev.azure.com" && u.IsDefaultPort && u.UserInfo.Length == 0;
}

public static class Digest
{
    public static string Of(params string[] values) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join('\0', values).Replace("\r\n", "\n"))));
    public static bool Valid(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);
    // Keep existing User Story checkpoints valid. Changing work-item type requires new approval.
    public static string Story(Boards.Ticket item) => item.Type == "User Story"
        ? Of(item.Title, item.Criteria ?? "", item.Parent?.ToString() ?? "")
        : Of(item.Type, item.Title, item.Criteria ?? "", item.Parent?.ToString() ?? "");
}

public sealed record GitProof(string? Revision, bool OnTrunk, string? Problem = null);
public sealed record FeatureFiles(Checkpoint? Shared, Checkpoint? Pending, Dictionary<string, string> Documents,
    CaseDraft[] Cases, string[] Selected, string? Activity)
{
    internal string? ReviewedTarget(int story, string hash)
    {
        // QA drafts can change independently of the approved scope and repository.
        if (Shared is null || Shared.Artifacts.Any(a => a.Name != Workflow.StoryDraft &&
            (!Documents.TryGetValue(a.Name, out var text) || Digest.Of(text) != a.Hash)))
        {
            return null;
        }

        if (Pending is not null && (Pending.Through != "5.1" || !Pending.Artifacts.SequenceEqual(Shared.Artifacts) ||
            !Pending.Stories.SequenceEqual(Shared.Stories)))
        {
            return null;
        }
        return Shared.RefinedTarget(story, hash);
    }
}
public interface IFeatureFiles
{
    Checkpoint? Shared(Workspace project, int id);
    FeatureFiles Read(Workspace project, int id);
    DeliveryCheck? Checked(Workspace project, int feature, int story);
    void SaveCheck(Workspace project, int feature, int story, DeliveryCheck check);
    void SavePending(Workspace project, Checkpoint approved);
    void Prepare(Workspace project, Checkpoint checkpoint);
    void Select(Workspace project, int id, string[] keys);
    void Activity(Workspace project, int id, string message);
    Task<GitProof> Inspect(Workspace project, Checkpoint checkpoint, CancellationToken ct);
}
