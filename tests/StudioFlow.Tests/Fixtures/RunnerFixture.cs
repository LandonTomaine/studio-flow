using System.Text.Json;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.ConfigureQueue;
using StudioFlow.Application.Delivery.ControlRun;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Delivery.QueueStory;
using StudioFlow.Application.Delivery.StoryHandoff;
using StudioFlow.Application.Delivery.WatchReviews;
using StudioFlow.Application.Features.ReadFeature;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.CheckReadiness;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Tests.Fixtures;

public sealed class RunnerFixture : TimeProvider, IProjects, IDeliveryRepository, IConversations, INativeCodex, ICodexModels, IDisposable
{
    // Shared with the browser fixture, which does not load a test framework.
    private sealed class UnexpectedSession(string message) : Exception(message);
    private static void Require(bool expected,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(expected))] string? check = null)
    {
        if (!expected)
        {
            throw new UnexpectedSession($"Unexpected simulated session state. Expected {check}.");
        }
    }

    public readonly Pilot Pilot = new();
    public readonly Guid Original = Guid.NewGuid();
    public Workspace Project = Pilot.Work;
    public int? TestCount = 2;
    public bool TestSuccess = true;
    public bool SkipFull;
    public bool ForceEarlyPublication;
    public Func<Run, Func<AgentEvent, Task>, Task>? RunTest;
    public Func<Run, Task<string?>>? LocalRevision;
    public int Publications;
    public List<string> Assignments { get; } = [];
    public string Revision = new('b', 40);
    public readonly string Folder;
    private readonly bool ownsFolder;
    public RunFiles Runs => new(new LocalFiles(Folder));
    private AuthorizeStory Authority => new(new CheckPosition(Pilot, this, this, Pilot), new CheckReadiness(Pilot), new ReadFeature(Pilot));
    public ConfigureQueue Defaults => new(new QueuePreferences(new LocalFiles(Folder)), this, this);
    public bool CodexDelivery;
    public int Prepared;
    public QueueStory Queue => new(Authority, Runs, this, Defaults, CodexDelivery, Writes);
    public StudioFlow.Application.Delivery.WorkInCodex.WorkInCodex Interactive => new(Authority, new(Pilot, this), Runs, this);
    public CodexModel[] Models = [new("alpha", "Alpha", ["medium", "high"]), new("beta", "Beta", ["high", "persistent"])];
    public int ModelReads;
    public Action? OnModelRead;
    public string? WrongModel;
    public string? WrongEffort;
    public Reviewer? UnexpectedChoice;
    public List<QueueSettings?> Executed { get; } = [];
    public ReviewChoices? ReviewChoices = new(true, []);
    public Task<CodexCatalog> List(CancellationToken ct)
    {
        ModelReads++;
        OnModelRead?.Invoke();
        return Task.FromResult(new CodexCatalog(Models, ReviewChoices));
    }
    public DriveRun Driver => new(Runs, this, Authority, this, this, this);
    public MemoryStoryUpdates Writes { get; }
    public StoryHandoff Board => new(Runs, Pilot, Writes, this, Authority, this);
    public WatchReviews Watch => new(Runs, this, this, this, Board);
    public ReviewPage Current(CheckState state = CheckState.Passed, bool reviewed = true, bool linked = true,
        string? demo = "https://example.org/demo", int attempt = 1, params ReviewComment[] comments) =>
        new(true, comments, Revision, new(Revision, linked, reviewed, demo, Project.Map.Targets.Single().Delivery!.Definitions()
            .Select(id => new BuildCheck(id, 95, attempt, Revision, state)).ToArray()));
    public ControlRun Controls => new(Runs, this, Authority, this);
    public Evidence Evidence = new(false, null, null, false, null, false);
    public ReviewPage Page = new(true, [], null);
    public int Created;
    public int Connections;
    public int Turns;
    public int Reviews;
    public Action<Run>? BeforeInspect;
    public Func<Run, Task>? PublishCommand;
    public Action<Run>? AfterRemotePublication;
    public string? ServerCompletedTurn;
    public int Opened;
    public bool Takeover;
    public bool WrongThread;
    public bool Interrupted;
    public bool WriterBusy;
    public bool InitializeFailed;
    public bool StartUncertain;
    public bool ReviewMalformed;
    public bool ReviewDenied;
    public Action<int>? BeforeReview;
    public bool ForeignTurn;
    public bool ReviewerMismatch;
    public object? Sandbox = new { type = "readOnly", networkAccess = false };
    public FileSandbox? SandboxAfterReviewer;
    public bool PermissionInterrupted;
    public Reviewer CurrentReviewer = Reviewer.User;
    public List<Reviewer?> Requests { get; } = [];
    public List<Reviewer> TurnReviewers { get; } = [];
    public Func<Run, Reviewer?, Reviewer>? Reply;
    public Action<Run>? OnTurn;
    public bool Denied;
    public bool SkipTest;
    public AgentEvent[] AdditionalValidationEvents = [];
    public bool StillRunning;
    public string LastAssignment = "";
    public Guid? ExpectedHold;
    public List<Guid?> ThreadIds { get; } = [];
    public RunnerFixture(string? folder = null)
    {
        ownsFolder = folder is null;
        Folder = folder ?? Path.Combine(Path.GetTempPath(), "studio-flow-test-" + Guid.NewGuid().ToString("N"));
        Pilot.Ready();
        Writes = new(Pilot);
    }
    public Task<Run> Add() => Add(null);
    public Task<Run> Add(QueueSettings? settings) => Queue.Handle(Project, 10, Pilot.Story.Id, "app", default, Pilot.Story.Rev, settings);

    // Model a saved pre-upgrade run. Production always queues the current schema.
    public async Task<Run> ExistingV1(QueueSettings? settings = null)
    {
        var run = await Add(settings);
        LocalFiles.Write(Path.Join(Folder, "runs", $"{run.Id:N}.json"), run with { Schema = 1, Policy = null });
        return Runs.Get(run.Id);
    }

    public async Task Deliver(Guid id)
    {
        await Driver.Handle(id, default);
        if (Runs.Get(id) is { Stage: Stage.Preparing, Purpose: Purpose.Publish })
        {
            await Driver.Handle(id, default);
        }
    }
    public override DateTimeOffset GetUtcNow() => Pilot.Now;
    public void Advance(int minutes = 5) => Pilot.Now = Pilot.Now.AddMinutes(minutes);
    public Workspace[] OtherProjects = [];
    public IReadOnlyList<Workspace> List() => [Project, .. OtherProjects];
    public Workspace Get(string key) => Project;
    public ProjectMap Shared(string path, string key) => Pilot.Work.Map;
    public void Update(Workspace expected, Workspace workspace) => throw new NotSupportedException();
    public void Save(Workspace workspace) => throw new NotSupportedException();
    public Task<Evidence> Inspect(Workspace project, Run run, CancellationToken ct)
    {
        BeforeInspect?.Invoke(run);
        return Task.FromResult(Evidence);
    }
    public void PrepareCodexWorkspace(Run run) => Prepared++;
    public Task<string> Create(Workspace project, Run run, CancellationToken ct)
    {
        Created++;
        var start = run.Policy is null ? Revision : new string('a', 40);
        Evidence = Evidence with { WorktreeExists = true, Head = start };
        return Task.FromResult(start);
    }
    public Task<string?> CleanRevision(Run run, CancellationToken ct) =>
        LocalRevision is null ? Task.FromResult<string?>(Revision) : LocalRevision(run);
    public Task<string> TestDelivery(Workspace project, Target target, Run? run, string folder, int pr, string revision, CancellationToken ct) =>
        TestSuccess && revision == Revision && pr == 123 && folder == (run?.Worktree ?? project.TargetPath(target.Name))
            ? Task.FromResult("feature/11_filter") : throw new FlowException("Test checkout mismatch.");
    public ReviewTarget? LastReview;
    public string[] RequiredPrUrls(Workspace project, Run run) =>
        DeliveryRepositoryForTests?.RequiredPrUrls(project, run) ?? run.Reported;
    public IDeliveryRepository? DeliveryRepositoryForTests;
    public Task<RequiredReview[]> ReportedReviews(Workspace project, Run run, CancellationToken ct) =>
        Task.FromResult(Array.Empty<RequiredReview>());
    public Task<bool> RemoveMergedWorktree(Workspace project, Run run, RequiredReview review, CancellationToken ct) =>
        throw new UnexpectedSession("The fixture has no verified merged worktree.");

    public Task<ReviewPage> Review(Workspace project, ReviewTarget target, CancellationToken ct)
    {
        Reviews++;
        LastReview = target;
        BeforeReview?.Invoke(Reviews);
        if (ReviewDenied)
        {
            throw new FlowException("PR read denied.", denied: true);
        }

        if (ReviewMalformed)
        {
            throw new KeyNotFoundException("Unexpected private response");
        }

        return Task.FromResult(Page);
    }
    public void Open(Guid thread)
    {
        Require(Original == thread);
        if (ExpectedHold.HasValue)
        {
            Require(Hold.TakenOver == Runs.Get(ExpectedHold.Value).Hold);
        }

        Opened++;
    }
    public IConversation Create(Reviewer? requested = null) => new Session(this, requested);
    private sealed class Session(RunnerFixture fixture, Reviewer? requested) : IConversation
    {
        public async Task<ThreadInfo> Connect(Run run, CancellationToken ct, Func<bool>? beginThread = null, bool execution = false)
        {
            fixture.Connections++;
            if (fixture.InitializeFailed)
            {
                throw new FlowException("App Server unavailable.");
            }

            if (execution && run.Settings is { } settings && (settings.Model is not null || settings.Reviewer is not null))
            {
                ModelChoice.Verify(settings, await fixture.List(ct));
            }

            string model = fixture.WrongModel ?? run.Settings?.Model ?? "alpha";
            string? effort = fixture.WrongEffort ?? run.Settings?.Effort;
            if (!run.Thread.HasValue)
            {
                Require(beginThread is not null && beginThread());
                if (fixture.StartUncertain)
                {
                    throw new FlowException("Lost start response.");
                }
            }
            else
            {
                Require(beginThread is null);
            }

            fixture.ThreadIds.Add(run.Thread);
            if (fixture.WriterBusy)
            {
                throw new FlowException("This conversation already has an active writer.");
            }

            _ = NativeReview.Arguments(run, requested);
            fixture.Requests.Add(requested);
            var reviewer = fixture.Reply?.Invoke(run, requested) ?? requested ?? fixture.CurrentReviewer;
            fixture.CurrentReviewer = reviewer;
            // Supply a native envelope, not a pre-approved ThreadInfo. The same
            // parser handles ownership, idle status and reviewer confirmation.
            var last = fixture.ForeignTurn ? "other" : fixture.ServerCompletedTurn ?? run.ActiveTurn ?? run.LastTurn;
            var status = fixture.StillRunning ? "inProgress" : fixture.Interrupted ? "interrupted" :
                fixture.ServerCompletedTurn is not null || run.ActiveTurn is null && last is not null ? "completed" : null;
            string? content = !fixture.ForeignTurn && fixture.ServerCompletedTurn == last ? fixture.LastAssignment : null;
            var response = JsonSerializer.SerializeToElement(new
            {
                approvalsReviewer = fixture.ReviewerMismatch ? null : reviewer switch
                {
                    Reviewer.User => "user",
                    Reviewer.AutoReview => "auto_review",
                    _ => (string?)null
                },
                approvalPolicy = "on-request",
                cwd = run.Worktree,
                sandbox = fixture.Sandbox,
                model,
                reasoningEffort = effort,
                thread = new
                {
                    id = fixture.WrongThread ? Guid.NewGuid() : fixture.Original,
                    cwd = run.Worktree,
                    status = new { type = fixture.StillRunning ? "active" : "idle" },
                    turns = last is null ? [] : new[]
                    {
                        new { id = last, status, items = new[] { new { type = "userMessage", content = new[] { new { text = content } } } } }
                    }
                }
            });
            await using var adapter = new AppServer(requested);
            return adapter.DescribeConnection(response, run);
        }

        public Task<ThreadInfo> SetReviewer(Run run, ThreadInfo current, CancellationToken ct)
        {
            Require(fixture.Runs.Get(run.Id).ReviewerLocked);
            Require(current.Id == run.Thread);
            Require(!current.Busy);
            fixture.Requests.Add(run.Settings!.Reviewer);
            var reviewer = fixture.UnexpectedChoice ?? run.Settings.Reviewer!.Value;
            fixture.CurrentReviewer = reviewer;
            return Task.FromResult(current with
            {
                Reviewer = reviewer,
                NativeControls = reviewer.ToString(),
                Sandbox = fixture.SandboxAfterReviewer ?? current.Sandbox
            });
        }

        public Task<bool> Interrupt(Guid thread, string turn, CancellationToken ct)
        {
            Require(fixture.Original == thread);
            Require("turn-1" == turn);
            fixture.Interrupted = true;
            fixture.StillRunning = false;
            return Task.FromResult(true);
        }

        public async Task<Outcome> Drive(Run run, string input, Func<AgentEvent, Task> observe, Func<bool> held, CancellationToken ct)
        {
            Require(fixture.Original == fixture.Runs.Get(run.Id).Thread);
            Require(!held());
            fixture.LastAssignment = input;
            fixture.Assignments.Add(input);
            fixture.Turns++;
            fixture.TurnReviewers.Add(fixture.CurrentReviewer);
            fixture.Executed.Add(run.ConfirmedSettings);
            await observe(new("Turn", "Started", "turn-" + fixture.Turns));
            fixture.OnTurn?.Invoke(fixture.Runs.Get(run.Id));
            if (fixture.PermissionInterrupted)
            {
                await observe(new("Permission", "Native command request needs review."));
                return new("interrupted", "Permission required.");
            }
            if (fixture.Denied)
            {
                await observe(new("Native review", "Native review denied the operation.", Passed: false));
                return new("completed", "Native review denied the operation.");
            }
            if (fixture.Takeover)
            {
                fixture.ExpectedHold = run.Id;
                fixture.Controls.Suspend(run.Id, Hold.TakenOver);
                Require(held());
                return new("interrupted");
            }
            if (run.Purpose != Purpose.Publish)
            {
                fixture.Evidence = fixture.Evidence with { Head = fixture.Revision };
                async Task Test(string command)
                {
                    await observe(new("Command", command, Command: command, Item: "test"));
                    await observe(new("Command status", "exit", Command: command, Passed: fixture.TestSuccess,
                        Item: "test", Tests: fixture.TestCount));
                }
                if (fixture.RunTest is not null)
                {
                    await fixture.RunTest(run, observe);
                }
                else if (!fixture.SkipTest)
                {
                    await Test(run.Validate);
                }

                if (!fixture.SkipFull && run.Policy?.Plan.Full is string full && full != run.Validate &&
                    run.FullTest?.Revision != fixture.Revision)
                {
                    await Test(full);
                }

                foreach (var item in fixture.AdditionalValidationEvents)
                {
                    await observe(item);
                }

                if (run.Policy is not null && !fixture.ForceEarlyPublication)
                {
                    return new("completed");
                }
            }
            if (run.Purpose == Purpose.Publish && fixture.PublishCommand is not null)
            {
                await fixture.PublishCommand(fixture.Runs.Get(run.Id));
                return new("completed");
            }
            fixture.Publications++;
            fixture.Evidence = new(true, fixture.Revision, fixture.Revision, false,
                new PullRequest("reader", 123, run.Title, "active", Pilot.Remote + "/pullrequest/123", fixture.Revision), true);
            fixture.AfterRemotePublication?.Invoke(fixture.Runs.Get(run.Id));
            return new("completed");
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        if (ownsFolder && Directory.Exists(Folder) && Path.GetDirectoryName(Path.GetFullPath(Folder)) == Path.TrimEndingDirectorySeparator(Path.GetTempPath())
            && Path.GetFileName(Folder).StartsWith("studio-flow-test-", StringComparison.Ordinal))
        {
            if (OperatingSystem.IsWindows())
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var file in Directory.EnumerateFiles(Folder, "*", options))
                {
                    File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
                }
            }
            Directory.Delete(Folder, true);
        }
    }
}
