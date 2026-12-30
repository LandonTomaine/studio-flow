using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Boards.ReadBoard;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.ConfigureQueue;
using StudioFlow.Application.Delivery.ControlRun;
using StudioFlow.Application.Delivery.ControlRunner;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Delivery.PublishDemo;
using StudioFlow.Application.Delivery.PublishStory;
using StudioFlow.Application.Delivery.QueueStory;
using StudioFlow.Application.Delivery.ShowDelivery;
using StudioFlow.Application.Delivery.StoryHandoff;
using StudioFlow.Application.Delivery.WatchReviews;
using StudioFlow.Application.Delivery.WorkInCodex;
using StudioFlow.Application.Features;
using StudioFlow.Application.Features.CheckDelivery;
using StudioFlow.Application.Features.PrepareCheckpoint;
using StudioFlow.Application.Features.ReadFeature;
using StudioFlow.Application.Features.RecordApproval;
using StudioFlow.Application.Features.SelectCases;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;
using StudioFlow.Application.Projects.CheckReadiness;
using StudioFlow.Application.Projects.FinishSetup;
using StudioFlow.Application.Projects.RefreshProject;
using StudioFlow.Application.Projects.RegisterProject;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Git;
using StudioFlow.Infrastructure.Processes;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure;

// Explicit composition for the three local entry points. No service location inside use cases.
public sealed class Studio : IDisposable
{
    private readonly HttpClient http = AzureQueries.Http();
    public LocalFiles Files { get; }
    public IProjects Projects { get; }
    public IFeatureFiles Features { get; }
    public BootstrapProject Bootstrap { get; }
    public SetupHandoff? SetupRequests { get; }
    public RegisterProject Register { get; }
    public FinishSetup Setup { get; }
    public SetupStory SetupStory { get; }
    public CheckReadiness Readiness { get; }
    public ReadBoard Board { get; }
    public CheckPosition Position { get; }
    public ReadFeature Feature { get; }
    public CheckDelivery CheckDelivery { get; }
    public RecordApproval Approve { get; }
    public PrepareCheckpoint Prepare { get; }
    public SelectCases Select { get; }
    public RunFiles Runs { get; }
    public QueueStory Queue { get; }
    public PublishStory Publish { get; }
    public PublishDemo PublishDemo { get; }
    public WorkInCodex Interactive { get; }
    public PrepareCases Cases { get; }
    public string? ProductFolder { get; } = BootstrapChat.FindCheckout();
    public ConfigureQueue QueueDefaults { get; }
    public ControlRun Control { get; }
    public ControlRunner Runner { get; }
    public ShowDelivery Delivery { get; }
    public DriveRun Drive { get; }
    public WatchReviews Reviews { get; }

    public WorkItemQueuePreview PreviewQueue(Workspace project) =>
        new(project, new ProjectMembership(Projects.List(), Features), Features);

    public Studio(string? data = null, ITeamBoard? teamBoard = null, TimeProvider? time = null,
        Guid? terminalRun = null, ICodexModels? codexModels = null,
        ISetupCodex? setup = null, ISetupAccess? access = null, IRunnerStart? runnerStart = null, IBuildPolicies? buildPolicies = null)
    {
        var clock = time ?? TimeProvider.System;
        var checkout = new Checkout();
        var auth = new AzureCli(clock);
        var queries = new AzureQueries(http, auth);
        var board = teamBoard ?? new TeamBoard(queries, clock);
        Files = new LocalFiles(data);
        Projects = new ProjectFiles(Files);
        Features = new FeatureFilesStore(Files, checkout);
        Register = new(Projects, checkout, ProductFolder);
        var checks = new RepoChecks(checkout, ProductFolder, Files);
        Readiness = new(checkout, Projects, checks);
        Board = new(board, clock);
        SetupStory = new(Projects, Board, clock);
        Position = new(board, clock, Projects, Features);
        PublishDemo = new(Position, teamBoard is null ? new DemoAttachments(queries, Files) : board as IDemoAttachments);
        Feature = new(Features);
        Runs = new(Files);
        Runner = new(Runs, runnerStart ?? (teamBoard is null ? new LocalRunnerStart(Files) : null), clock);
        var repository = new DeliveryRepository(checkout, auth, queries);
        CheckDelivery = new(Features, board, repository, Runs, clock);
        var handoff = new VerifyHandoff(board, repository, Runs, clock, Features);
        Approve = new(Features, board, clock, Runs, handoff);
        Prepare = new(Features, board, checkout, handoff);
        Select = new(Features);
        Setup = new(Projects, Register, new RefreshProject(Projects, Register, Runs), Readiness, checks,
            buildPolicies ?? new BuildPolicies(teamBoard is null ? queries : null));
        var authority = new AuthorizeStory(Position, Readiness, Feature);
        QueueDefaults = new(new QueuePreferences(Files), codexModels ?? new CodexModels(), clock, userDefaultsOnly: true);
        // A substituted board must never fall through to the real Azure writer.
        var updates = teamBoard is null ? new StoryUpdates(queries) : board as IStoryUpdates;
        Queue = new(authority, Runs, clock, QueueDefaults, updates: updates, views: Board);
        Interactive = new(authority, Board, Runs, clock);
        Cases = new(Position);
        Publish = new(Runs, Projects, authority, repository, clock);
        Control = new(Runs, new NativeCodex(), authority, clock);
        Delivery = new(Runs, Readiness, clock, Projects, Features);
        Drive = new(Runs, Projects, authority, repository, new AppServerFactory(terminalRun), clock);
        var port = int.TryParse(Environment.GetEnvironmentVariable("STUDIOFLOW_PORT"), out var value)
            && value is >= 1024 and <= 65535 ? value : 5311;
        SetupRequests = ProductFolder is null ? null : new SetupHandoff(ProductFolder, Files.Root, port);
        Bootstrap = new(setup ?? new SetupCodex(ProductFolder, Files.Root, port, NativeCodex.TryLaunch),
            new SetupStore(Files), access ?? new SetupAccess(
                teamBoard is null ? () => new AzureQueries(http, new AzureCli(clock)) : null, clock), Register, checkout);
        Reviews = new(Runs, Projects, repository, clock, updates is null ? null :
            new StoryHandoff(Runs, board, updates, repository, authority, clock, port));
    }

    public void Dispose() => http.Dispose();
}
