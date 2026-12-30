using StudioFlow.Application.Boards;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery;

public enum Stage { Queued, Preparing, Opening, Driving, Watching, Blocked, Closed }
public enum DeliveryReport { Ready, Waiting, Blocked, WaitingReview, WaitingChecks, WaitingBoth, WaitingPublish }
public enum Hold { None, Paused, Stopped, TakenOver }
public enum Interruption { None, Pending, Confirmed, Failed }
public enum Purpose { Implement, Recover, Feedback, Publish, Verify }
public enum Reviewer { Unknown, User, AutoReview }
public enum FileSandbox { Unverified, FullAccess, ReadOnly, WorkspaceWrite }
public sealed record ReviewAttempt(Guid Thread, Guid Dispatch, Reviewer Prior, bool Restored);
public sealed record Activity(DateTimeOffset At, string Kind, string Text)
{
    public string? CommandKey { get; init; }
    public string? CommandStatus { get; init; }
    public string? CommandOutput { get; init; }
}
public sealed record ReviewComment(string Key, string Body, bool Deleted = false, bool System = false, bool Own = false);
public sealed record ReviewPage(bool Active, ReviewComment[] Comments, string? Revision, PrChecks? Checks = null)
{
    public bool Merged { get; init; }
}
public sealed record Validation(string Command, string Revision, DateTimeOffset At, bool Passed)
{
    public string? Turn { get; init; }
    public int? Tests { get; init; }
}
public enum RunnerMode { Offline, Starting, Running, Paused, Draining, Stopping, Unconfirmed }
public sealed record Heartbeat(DateTimeOffset At, int Process, Guid? Active)
{
    public Guid Owner { get; init; }
    public Guid Version { get; init; }
    public RunnerMode Mode { get; init; }
}

public sealed record Run(Guid Id, string Project, int? Feature, int Story, string Title, string Target,
    string Remote, string Base, string Workflow, string Validate, string ScopeHash, string Worktree, string Branch,
    DateTimeOffset Created)
{
    public int Schema { get; init; } = 1;
    public string TicketType { get; init; } = "User Story";
    public long Sequence { get; init; }
    public string CheckoutFolder(string target) => target == Target ? "checkout" : $"checkout-{target}";
    public static string RetainedFolder(string target) => $"retained-{target}";
    public bool CodexDelivery { get; init; }
    public Guid? ContinuesRun { get; init; }
    public string? PreviousRunFolder { get; init; }
    public bool ManualHandoff { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? ContinuedIn { get; init; }
    public bool RequiresNewChat => CodexDelivery && (ManualHandoff || Hold == Hold.TakenOver || AwaitingWriter ||
        Activity.Any(a => a.Kind == "Control" && a.Text.StartsWith("Manual hold saved", StringComparison.Ordinal) &&
            a.Text.EndsWith("TakenOver.", StringComparison.Ordinal)));
    public bool CanContinueInNewChat => RequiresNewChat && !InFlight && Stage != Stage.Closed && Thread.HasValue &&
        !ReviewerLocked && !ThreadUncertain && !UnconfirmedTurn && !RecoveryHoldsSlot && Dispatch is null &&
        ActiveTurn is null && Interruption != Interruption.Pending && Intent is null;
    public DeliveryReport? CodexReport { get; init; }
    public DeliveryPolicy? Policy { get; init; }
    public Validation? FullTest { get; init; }
    public Publication? Publication { get; init; }
    public string? Publisher { get; init; }
    public PrChecks? Checks { get; init; }
    public Handoff? Handoff { get; init; }
    public Blocker? Blocker { get; init; }
    public BoardIntent? Intent { get; init; }
    // Current runs retain required PR URLs across feedback turns. Legacy runs store blocker markers.
    public string[] Reported { get; init; } = [];
    public string? BoardMessage { get; init; }
    public Stage Stage { get; init; } = Stage.Queued;
    public Hold Hold { get; init; }
    public Interruption Interruption { get; init; }
    public Purpose Purpose { get; init; }
    public Guid? Thread { get; init; }
    public bool ThreadUncertain { get; init; }
    public string? ActiveTurn { get; init; }
    public string? LastTurn { get; init; }
    public Guid? Dispatch { get; init; }
    public Guid? CompletedDispatch { get; init; }
    public string? BaseRevision { get; init; }
    public string? Head { get; init; }
    public string? RemoteHead { get; init; }
    public Validation? Tested { get; init; }
    public PullRequest? Pr { get; init; }
    public bool Linked { get; init; }
    public int ModelTurns { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public QueueSettings? Settings { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public QueueSettings? ConfirmedSettings { get; init; }
    public string? NativeControls { get; init; }
    public Reviewer OriginalReviewer { get; init; }
    public ReviewAttempt? Review { get; init; }
    public bool ReviewerMismatch { get; init; }
    // One pending verification, never permission to retry delivery.
    public bool CheckReviewer { get; init; }
    // A scoped turn is complete, but its reviewer and delivery receipts have
    // not both been reconciled yet. This is distinct from a running turn.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReconciliationPending { get; init; }
    public bool Merged => CodexDelivery && Stage == Stage.Closed && !Held && Linked && Pr?.Status == "completed";
    public bool HoldsSlot => ContinuedIn is null && (RecoveryHoldsSlot ||
        CodexDelivery && (Stage == Stage.Blocked || Held && InFlight ||
            Stage == Stage.Queued && (Thread.HasValue || ContinuesRun.HasValue)));
    public bool CanRelease => CodexDelivery && ContinuedIn is null && (Stage == Stage.Blocked || Held && Stage == Stage.Queued) &&
        !RecoveryHoldsSlot && !ReviewerLocked && ActiveTurn is null && Dispatch is null && Interruption != Interruption.Pending &&
        !AwaitingPermission && !CheckReviewer && Intent is null && (!ThreadUncertain || Thread is null && ModelTurns == 0);
    public bool RecoveryHoldsSlot => UnconfirmedTurn || ReconciliationPending && Held ||
        Stage == Stage.Blocked && (ReconciliationPending || Review is { Restored: false });
    public bool ReviewerLocked => Review is { Restored: false } || ReviewerMismatch;
    // Existing V1 files stored only a display label from a known server response.
    // Cross-check this hint on a fresh, unmodified connection before any opt-in.
    public Reviewer ExpectedReviewer => OriginalReviewer != Reviewer.Unknown ? OriginalReviewer :
        NativeControls?.StartsWith("User · ", StringComparison.Ordinal) == true ? Reviewer.User :
        NativeControls?.StartsWith("Codex Auto-review · ", StringComparison.Ordinal) == true ? Reviewer.AutoReview :
        Reviewer.Unknown;
    public int NativeApprovals { get; init; }
    public int NativeReviewStops { get; init; }
    public bool AwaitingPermission { get; init; }
    public bool PermissionStopped { get; init; }
    public string? Message { get; init; }
    public DateTimeOffset? LastPoll { get; init; }
    public DateTimeOffset? NextPoll { get; init; }
    public string? PollError { get; init; }
    public string[] Handled { get; init; } = [];
    public string[] Pending { get; init; } = [];
    public bool ReviewedWithFreshTest { get; init; }
    public Activity[] Activity { get; init; } = [];
    public bool Held => Hold != Hold.None;
    internal static bool WriterConflict(string? message) =>
        message?.Contains("already has an active writer", StringComparison.OrdinalIgnoreCase) == true;
    public bool AwaitingWriter => Stage == Stage.Blocked && WriterConflict(Message);
    public bool UnconfirmedTurn => Interruption == Interruption.Failed ||
        Stage == Stage.Blocked && (ActiveTurn is not null || Dispatch.HasValue);
    public bool NeedsTurnStop => ActiveTurn is not null || Dispatch.HasValue || UnconfirmedTurn || Interruption == Interruption.Pending;
    public bool NeedsInitialTurnCheck => CodexDelivery && UnconfirmedTurn && CheckReviewer;
    public bool CanRetryRejectedModel => CodexDelivery && Stage == Stage.Blocked && ModelTurns <= 1 &&
        ActiveTurn is null && Dispatch is null && Intent is null && Pr is null && Publication is null &&
        Head is null && !ReviewerLocked && !ThreadUncertain && !RecoveryHoldsSlot && !UnconfirmedTurn &&
        !Activity.Any(a => a.Kind is "Command" or "Files" or "Tool") && RejectedModel(Message);

    private static bool RejectedModel(string? message)
    {
        if (message is null || !message.StartsWith('{'))
        {
            return false;
        }

        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(message);
            return json.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == System.Text.Json.JsonValueKind.Object &&
                error.TryGetProperty("code", out var code) && code.ValueKind == System.Text.Json.JsonValueKind.String &&
                code.GetString() == "model_not_found";
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    public string? Guidance => CanRetryRejectedModel
        ? "Codex rejected the model before running any commands. Choose a different model to queue a new attempt."
        : CodexDelivery && Stage == Stage.Blocked && (ReviewerLocked || UnconfirmedTurn)
        ? CheckReviewer
            ? "Checking whether the previous turn stopped. No new work will start."
            : "Studio Flow could not verify that the previous turn is ready to resume."
        : !CodexDelivery && ReviewerLocked
        ? Stage == Stage.Blocked
            ? "The original reviewer is unverified. Codex handoff, resume and follow-up are held. " + Message
            : "Codex handoff and follow-up are held until the original reviewer is verified on this thread."
        : CanContinueInNewChat
        ? "Codex Desktop can’t hand this chat back. Continue in Studio Flow to start a new chat for this ticket."
        : AwaitingWriter
        ? "Another Codex session is using this conversation. Finish there, leave the conversation, then choose Resume ticket here."
        : WaitingForDelivery && PollError is not null ? PollError
        : WaitingForDelivery ? CodexReport switch
        {
            DeliveryReport.Ready => "Review and merge the required PRs in Azure Repos. Leave work item completion off. Decide when to move the ticket to Validate after verification.",
            DeliveryReport.WaitingPublish => "The pull request is prepared but not open. Resume the ticket and review the request to open it in Codex.",
            DeliveryReport.WaitingReview => "The pull request is open. Choose Have Studio Flow check PR feedback when a reviewer responds.",
            DeliveryReport.WaitingChecks => "Wait for the pull request checks to finish, then choose Have Studio Flow check PR feedback.",
            DeliveryReport.WaitingBoth => "When review and checks have results, choose Have Studio Flow check PR feedback.",
            _ => "Choose Have Studio Flow check PR feedback to recheck the pull request."
        } : Message;
    public bool CanCheckPrFeedback => WaitingForDelivery && CodexReport != DeliveryReport.WaitingPublish;
    public bool NeedsAttention => Stage != Stage.Closed &&
        (Held || AwaitingPermission || PollError is not null || Stage == Stage.Blocked && !WaitingForDelivery);
    public bool WaitingForDelivery => CodexDelivery && Stage == Stage.Blocked && !Held && !ReviewerLocked && !UnconfirmedTurn &&
        Blocker is null && Message is null && !PermissionStopped && !AwaitingPermission &&
        CodexReport is DeliveryReport.Ready or DeliveryReport.Waiting or DeliveryReport.WaitingReview or DeliveryReport.WaitingChecks or DeliveryReport.WaitingBoth or DeliveryReport.WaitingPublish;
    public bool InFlight => Stage is Stage.Preparing or Stage.Opening or Stage.Driving;
    public bool FastPassed => Passed(Tested, Validate);
    public bool LocalPassed => FastPassed && (Policy?.Plan.Full is not string full ||
        full == Validate || Passed(FullTest, full));
    public bool TestedHead => LocalPassed && (Pr is null || (Pr.Revision == Head && RemoteHead == Head));
    // Publication identity and reviewer restoration are independent gates.
    internal bool AllowsStoryWrites => !CodexDelivery && Purpose != Purpose.Verify && Publication?.AccessDenied != true;
    public bool ReadyForHandoff => Policy is not null && AllowsStoryWrites && Stage == Stage.Watching && !Held && !ReviewerLocked &&
        Thread is not null && Thread != Guid.Empty && !ThreadUncertain && !AwaitingPermission && !PermissionStopped &&
        !UnconfirmedTurn && ActiveTurn is null && Dispatch is null && Pending.Length == 0 && PollError is null && Intent is null &&
        Head is { Length: 40 or 64 } && Head.All(char.IsAsciiHexDigit) &&
        Pr is { Status: "active" } && Linked && TestedHead && Checks is not null && Checks.Revision == Head &&
        Publication is { Dispatch: not null } && Publication.Revision == Head && Checks.Complete(Policy.Plan);
    public bool VerifiedHandoff => ReadyForHandoff && Handoff is { StoryRev: > 0, Column: "Validate" or "Sign-off" or "Sign Off" }
        && Handoff.Revision == Head && Handoff.At >= Created;

    private bool Passed(Validation? receipt, string command) => receipt is { Passed: true } &&
        receipt.Command == command && receipt.Revision == Head &&
        (Policy is null || receipt is { Tests: > 0, Turn.Length: > 0 } && receipt.At >= Created);
    public string Status => ContinuedIn.HasValue ? "Continued in a new chat"
        : Stage == Stage.Blocked && (UnconfirmedTurn || CodexDelivery && ReviewerLocked) ? "Run interrupted"
        : ReviewerLocked && Stage == Stage.Blocked ? "Check original Codex reviewer"
        : !CodexDelivery && ReviewerLocked && Stage == Stage.Driving && ActiveTurn is null && !Held ? "Checking Codex reviewer"
        : ReviewerLocked && Stage == Stage.Watching ? "Verifying original reviewer"
        : CodexDelivery && Stage == Stage.Closed && Hold == Hold.Stopped ? "Cancelled"
        : Hold == Hold.TakenOver && Interruption == Interruption.Pending ? "Stopping runner turn"
        : Held ? Hold switch
        {
            Hold.TakenOver => "Manual control in Codex",
            Hold.Stopped => "Stopped",
            _ => "Paused"
        } : Stage switch
        {
            Stage.Preparing when ReconciliationPending => "Checking previous publication",
            Stage.Preparing when Purpose == Purpose.Publish => "Ready to publish",
            Stage.Queued when Purpose == Purpose.Feedback => CodexDelivery ? "PR feedback check queued" : "Review fix queued",
            Stage.Watching when PollError is not null => "Review check stale",
            Stage.Watching when VerifiedHandoff => $"Verified · {Handoff!.Column}",
            Stage.Watching when Policy is not null => WatchStatus(),
            Stage.Watching => "Waiting for review",
            Stage.Blocked when ReconciliationPending => "Resume to reconcile completed work",
            Stage.Blocked when CanContinueInNewChat => "Manual control in Codex",
            Stage.Blocked when AwaitingWriter => "Waiting for Codex to release the thread",
            Stage.Blocked when WaitingForDelivery && PollError is not null => "Check PR status",
            Stage.Blocked when WaitingForDelivery => CodexReport switch
            {
                DeliveryReport.Ready => "Waiting for merge",
                DeliveryReport.WaitingPublish => "Waiting to open PR",
                DeliveryReport.WaitingReview => "Waiting for PR review",
                DeliveryReport.WaitingChecks => "Waiting for PR checks",
                DeliveryReport.WaitingBoth => "Waiting for PR review and checks",
                _ => "Waiting for a result"
            },
            Stage.Blocked when CodexDelivery => "Blocked",
            Stage.Blocked => "Needs attention",
            Stage.Closed when CodexDelivery && Pr?.Status == "completed" => "Merged",
            Stage.Closed when CodexDelivery && CodexReport is null => "Attempt ended",
            Stage.Closed when CodexDelivery => "Codex reported ready",
            Stage.Closed => "PR closed",
            Stage.Opening => "Connecting to Codex",
            Stage.Driving when AwaitingPermission => "Waiting for a command decision in the runner terminal",
            Stage.Driving => Purpose == Purpose.Feedback ? "Review follow-up" : "Working in Codex",
            _ => Stage.ToString()
        };

    private string WatchStatus()
    {
        if (Checks is null)
        {
            return "Waiting for checks and review";
        }

        if (Checks.Builds.Any(c => c.State == CheckState.Failed))
        {
            return "PR checks failed";
        }

        if (Checks.Builds.Any(c => c.State is CheckState.Stale or CheckState.Missing))
        {
            return "Waiting for current PR checks";
        }

        if (Checks.Builds.Any(c => c.State != CheckState.Passed))
        {
            return "Waiting for PR checks";
        }

        if (!Checks.Reviewed)
        {
            return "Waiting for review";
        }

        return PrChecks.ValidLink(Checks.Demo) ? "Verifying handoff" : "Waiting for evidence";
    }

    internal Run NoteCommand(DateTimeOffset at, string key, string kind, string text)
    {
        var index = Array.FindLastIndex(Activity, a => a.CommandKey == key);
        var entry = index < 0 ? new Activity(at, "Command", "Command details not recorded") { CommandKey = key } : Activity[index];
        entry = kind switch
        {
            "Command" => entry with { Text = text },
            "Command status" => entry with { CommandStatus = text },
            _ => entry with { CommandOutput = AppendOutput(entry.CommandOutput, text) }
        };
        if (index < 0)
        {
            return this with { Activity = [.. Activity.TakeLast(119), entry] };
        }

        var updated = (Activity[])Activity.Clone();
        updated[index] = entry;
        return this with { Activity = updated };
    }

    private static string AppendOutput(string? prior, string text)
    {
        var combined = prior is null ? text : prior + "\n" + text;
        const int limit = 4000;
        return combined.Length > limit ? "[Earlier output omitted]\n" + combined[^limit..] : combined;
    }

    public Run Note(DateTimeOffset at, string kind, string text) => this with
    {
        Activity = [.. Activity.TakeLast(119), new(at, kind, text.Length <= 2000 ? text : text[..2000] + "…")]
    };
}

public interface IRuns
{
    string PathFor(Guid id);
    IReadOnlyList<Run> List();
    Run Get(Guid id);
    void Add(Run run);
    Run AddContinuation(Run original, DateTimeOffset now);
    Run Update(Guid id, Func<Run, Run> change);
    Heartbeat? Heartbeat();
    bool RunnerOwnsSlot();
}

public sealed record Evidence(bool WorktreeExists, string? Head, string? RemoteHead, bool Dirty, PullRequest? Pr, bool Linked)
{
    public string? Publisher { get; init; }
}
public sealed record RequiredReview(PullRequest Pull, Target Target, string Branch);

public interface IDeliveryRepository
{
    Task<Evidence> Inspect(Projects.Workspace project, Run run, CancellationToken ct);
    Task<string> Create(Projects.Workspace project, Run run, CancellationToken ct);
    void PrepareCodexWorkspace(Run run) => throw new FlowException("This runner cannot prepare a Codex workspace.");
    Task<string?> CleanRevision(Run run, CancellationToken ct);
    Task<string> TestDelivery(Workspace project, Target target, Run? run, string folder, int pr, string revision, CancellationToken ct);
    Task<ReviewPage> Review(Projects.Workspace project, ReviewTarget target, CancellationToken ct);
    string[] RequiredPrUrls(Workspace project, Run run);
    Task<RequiredReview[]> ReportedReviews(Workspace project, Run run, CancellationToken ct);
    Task<bool> RemoveMergedWorktree(Workspace project, Run run, RequiredReview review, CancellationToken ct);
}
public interface INativeCodex
{
    void Open(Guid thread);
}

public sealed record ThreadInfo(Guid Id, string? LastTurn, string? Status, bool Ours, bool Busy, string? NativeControls = null,
    bool ReviewerConfirmed = true, Reviewer Reviewer = Reviewer.Unknown, string? Model = null, string? Effort = null,
    FileSandbox Sandbox = FileSandbox.Unverified)
{
    public void RequireVerifiedSandbox()
    {
        if (Sandbox is FileSandbox.ReadOnly or FileSandbox.WorkspaceWrite or FileSandbox.FullAccess)
        {
            return;
        }

        throw new FlowException("Studio Flow could not verify the Codex filesystem sandbox. No turn started. Check Codex permissions before resuming, or take over in Codex.");
    }
}

public sealed record AgentEvent(string Kind, string Text, string? Turn = null, string? Command = null, bool? Passed = null,
    string? Item = null, int? Tests = null);
public sealed record Outcome(string Status, string? Error = null);
public interface IConversation : IAsyncDisposable
{
    Task<ThreadInfo> Connect(Run run, CancellationToken ct, Func<bool>? beginThread = null, bool execution = false);
    Task<ThreadInfo> SetReviewer(Run run, ThreadInfo current, CancellationToken ct);
    Task<bool> Interrupt(Guid thread, string turn, CancellationToken ct);
    Task<Outcome> Drive(Run run, string input, Func<AgentEvent, Task> onEvent, Func<bool> held, CancellationToken ct);
}
public interface IConversations
{
    IConversation Create(Reviewer? requested = null);
}
