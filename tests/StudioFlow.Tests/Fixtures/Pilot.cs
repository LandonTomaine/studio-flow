using StudioFlow.Application.Boards;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;

namespace StudioFlow.Tests.Fixtures;

public sealed class Pilot : ITeamBoard, IFeatureFiles, ICheckout
{
    public static readonly Guid Off = Guid.Parse("66666666-6666-6666-6666-666666666666");
    public const string Remote = "https://dev.azure.com/example/proof/_git/reader";
    public static readonly Workspace Work = new(new ProjectMap(1, "pilot", "Pilot", Remote, "main",
        new("example", "proof", "team", "Stories", "proof", "@current", Guid.NewGuid(), Off),
        [new("app", Remote, "main", "studioflow/workflow.md", "node --test", new(Builds: "42"))]), "home", new() { ["app"] = "code" });
    public static Scope Scope => Work.Map.Scope;
    public static readonly BoardDefinition Board = new(Guid.NewGuid(), "WEF_team_Kanban.Column",
        new[] { "Build", "Validate", "Sign-off", "Sign Off", "Team Backlog", "Refinement", "Done" }
            .Select(s => new Column(s == "Sign Off" ? Off : Guid.NewGuid(), s, s == "Done" ? "Closed" : "Active")).ToArray(),
        "proof", false, "sprint", "sprint");
    public Ticket Feature { get; set; } = new(10, 1, "Feature", "Find a book", "New", null, "proof", "sprint", null, [], [], []);
    public Ticket Story { get; set; } = new(11, 1, "User Story", "Filter", "Active", "Build", "proof", "sprint", 10, [], [], [15], "Match titles");
    public bool Unavailable { get; set; }
    public bool Stale { get; set; }
    public bool CaseMatches { get; set; } = true;
    public bool CaseDenied { get; set; }
    public bool CanValidate { get; set; } = true;
    public bool WorkflowAvailable { get; set; } = true;
    public int PositionReads { get; private set; }
    public ProjectMap Map { get; set; } = Work.Map;
    public BoardDefinition Definition { get; set; } = Board;
    public Scope? LastScope { get; private set; }
    public FeatureFiles Data { get; set; } = new(null, null, new() { ["PRD.md"] = "product", ["TDD.md"] = "design", ["story.md"] = "filter" },
        [new("find", "Search", "Type a", "One result", null, 11)], [], null);
    public GitProof Proof { get; set; } = new(new string('a', 40), true);
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
    public Task<Snapshot> Read(Scope scope, CancellationToken ct) =>
        Unavailable ? throw new FlowException("Access denied") : Task.FromResult(new Snapshot(Definition, [Feature, Story], Now));
    public Task<Position> Position(Scope scope, int id, CancellationToken ct)
    {
        PositionReads++;
        LastScope = scope;
        if (Unavailable)
        {
            throw new FlowException("Access denied");
        }

        return Task.FromResult(new Position(Definition, id == Feature.Id ? Feature : Story, Now, Stale));
    }
    public Task<string> AttachmentHash(Scope scope, Attachment attachment, CancellationToken ct) =>
        Task.FromResult(Digest.Of(Data.Documents[attachment.Name]));
    public Task<bool> VerifyCase(Scope scope, int id, CaseDraft draft, CancellationToken ct) =>
        CaseDenied ? throw new FlowException("Case read denied") : Task.FromResult(CaseMatches && id == 15 && draft.StoryId == 11);
    public Checkpoint? OtherCheckpoint { get; set; }
    public Checkpoint? Shared(Workspace project, int id) => project.Key == Map.Key ? Data.Shared : OtherCheckpoint;
    public FeatureFiles Read(Workspace project, int id) => Data;
    private readonly Dictionary<(int, int), DeliveryCheck> checks = [];
    public DeliveryCheck? Checked(Workspace project, int feature, int story) => checks.GetValueOrDefault((feature, story));
    public void SaveCheck(Workspace project, int feature, int story, DeliveryCheck check) => checks[(feature, story)] = check;
    public void SavePending(Workspace project, Checkpoint approved) => Data = Data with { Pending = approved };
    public void Prepare(Workspace project, Checkpoint checkpoint) => Data = Data with { Shared = checkpoint, Pending = null };
    public void Select(Workspace project, int id, string[] keys) => Data = Data with { Selected = keys };
    public void Activity(Workspace project, int id, string message) => Data = Data with { Activity = message };
    public Task<GitProof> Inspect(Workspace project, Checkpoint checkpoint, CancellationToken ct) => Task.FromResult(Proof);
    public Task<string> Origin(string path, CancellationToken ct) => Task.FromResult(Map.HomeRemote);
    public Task<string> Branch(string path, CancellationToken ct) => Task.FromResult("main");
    public bool HasFile(string path, string relative) => WorkflowAvailable;
    public bool CanRun(string path, string command) => CanValidate;

    public void Ready()
    {
        Feature = Feature with { Attachments = [new("PRD.md", "https://dev.azure.com/example/prd"), new("TDD.md", "https://dev.azure.com/example/design")] };
        var cp = new Checkpoint(1, Map.Key, 10, Workflow.Steps.Take(11).Select(s => new Approval(s.Number, "Test only", Now)).ToArray(),
            Data.Documents.Where(d => Workflow.Required.ContainsKey(d.Key))
                .Select(d => new Artifact(d.Key, Digest.Of(d.Value), "https://dev.azure.com/example/" + d.Key)).ToArray(),
            [new(Story.Id, "app", Digest.Story(Story))], []);
        Data = Data with { Shared = cp.Validate(Map.Key, 10) };
    }
}
