using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Boards;

public sealed record PullRequest(string Repository, int Number, string Title, string Status, string Url, string? Revision = null);
public sealed record Attachment(string Name, string Url);
public sealed record Ticket(int Id, int Rev, string Type, string Title, string State, string? Column,
    string Area, string Iteration, int? Parent, PullRequest[] PullRequests, Attachment[] Attachments,
    int[] Tests, string? Criteria = null)
{
    public string? Tags { get; init; }
    public bool Deliverable => Type is "User Story" or "Bug";
    public string Label => Type == "Bug" ? "bug" : "story";
}
public sealed record Column(Guid Id, string Name, string? UserStoryState)
{
    public string? BugState { get; init; }
    public string? StateFor(string type) => type switch { "User Story" => UserStoryState, "Bug" => BugState, _ => null };
    public bool IsTerminal { get; init; }
}
public sealed record BoardDefinition(Guid Id, string Field, Column[] Columns, string Area, bool IncludeChildren,
    string Iteration, string? CurrentIteration, string? Note = null)
{
    public string[] TeamAreas { get; init; } = [];
    public string[]? AreasWithChildren { get; init; }
    public string[] TeamIterations { get; init; } = [];
}
public sealed record Snapshot(BoardDefinition Definition, Ticket[] Tickets, DateTimeOffset At);
public sealed record Position(BoardDefinition Board, Ticket Story, DateTimeOffset Observed, bool Stale = false);
public sealed record BoardView(Snapshot? Snapshot, string? Error = null)
{
    public bool Connected => Error is null && Snapshot is not null;
    public IReadOnlyList<Ticket> Tickets => Snapshot?.Tickets ?? [];
    public IEnumerable<Ticket> Features => Tickets.Where(x => x.Type == "Feature").OrderByDescending(x => x.Id);
    public string Status => Connected ? Tickets.Count == 0 ? "No matching items" : "Connected"
        : Snapshot is null ? "Connection needed" : "Stale data";
    public Ticket? Feature(int id) => Features.FirstOrDefault(f => f.Id == id);
    public Ticket[] Stories(int id) => Tickets.Where(x => x.Parent == id && x.Deliverable).ToArray();
    public PullRequest[] PullRequests(int id) => Tickets.Where(x => x.Id == id || x.Parent == id)
        .SelectMany(x => x.PullRequests).DistinctBy(x => x.Url).ToArray();
}

public interface ITeamBoard
{
    Task<Snapshot> Read(Scope scope, CancellationToken ct);
    Task<Position> Position(Scope scope, int id, CancellationToken ct);
    Task<bool> VerifyCase(Scope scope, int caseId, Features.CaseDraft expected, CancellationToken ct);
    Task<string> AttachmentHash(Scope scope, Attachment attachment, CancellationToken ct);
}
