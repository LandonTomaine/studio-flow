using System.Text.Json;

namespace StudioFlow.Application.Projects.BootstrapProject;

public enum SetupState { SiteUnavailable, CheckFolder, InstallCodex, InstallCli, Unavailable, SignIn, Install, Enable, Update, Ready, Draft, Pending, Unsent, Waiting, Continue, WrongSession }
public enum SetupAction { Check, OpenCodex, Install, Start, Retry, Resume }
public sealed record ProjectChoice(string Key, string Home, string? Name = null, Scope? Scope = null,
    Dictionary<string, string>? Code = null, bool Join = false);

// Older previews have only Origin and Branch. They need a fresh review before registration.
public sealed record ProjectReview(Guid Id, ProjectChoice Choice, string Account, string Identity,
    Workspace? Selection = null, string? Origin = null, string? Branch = null);

public sealed record SetupDraft(Guid Id, long Created, string Folder, string Reference, string Digest)
{
    public string Invocation => $"$studio-flow:bootstrap-project \"{Reference}\"";
}

public sealed record ChecklistReceipt(string Turn, string Cursor);
public sealed record SetupVerification(SetupState State, string? First, ChecklistReceipt? Later);

public sealed record SetupSession(Guid Thread, string Binding, string? Turn = null, ProjectReview? Review = null,
    Guid? RetryId = null, string? SkillPath = null, SetupDraft? Draft = null, Guid? PendingThread = null,
    string? PendingTurn = null, ChecklistReceipt? Later = null);
public sealed record SetupResult(SetupState State, ProjectReview? Review = null, string? Notice = null, Guid? RetryId = null,
    SetupDraft? Draft = null, bool Original = false);

public interface ISetupStore
{
    IDisposable Lock();
    SetupSession? Current();
    void Save(SetupSession? session);
}

public interface ISetupCodex
{
    Task<SetupState> Inspect(SetupSession? session, CancellationToken ct, Action<SetupSession>? prepare = null);
    Task<SetupVerification> Verify(SetupSession candidate, CancellationToken ct);
    bool Open(SetupAction action, SetupSession? session = null);
}

public interface ISetupAccess
{
    Task<SetupProof> Inspect(Scope scope, string[] remotes, CancellationToken ct);
}

public sealed partial class BootstrapProject(ISetupCodex codex, ISetupStore store, ISetupAccess access,
    RegisterProject.RegisterProject register, ICheckout checkout)
{
    public async Task<SetupResult> Handle(SetupAction action, CancellationToken ct, Guid? retryId = null)
    {
        using var lease = action == SetupAction.Check ? null : store.Lock();
        var current = store.Current();
        bool fresh = action == SetupAction.Start && current is null;
        bool retry = action == SetupAction.Retry && current is { Turn: null, Review: null, Draft: null, RetryId: Guid saved }
            && saved != Guid.Empty && retryId == saved;
        var state = await codex.Inspect(current, ct, fresh || retry ? store.Save : null);
        if (fresh || retry)
        {
            current = store.Current();
        }

        if (state == SetupState.Continue && current is null)
        {
            return new(SetupState.WrongSession);
        }

        bool install = action == SetupAction.Install && state is SetupState.Install or SetupState.Enable or SetupState.Update;
        bool open = action == SetupAction.OpenCodex && state is SetupState.Unavailable or SetupState.SignIn;
        bool original = current is not null && current.Thread != Guid.Empty;
        bool resume = (action == SetupAction.Resume || retry && state == SetupState.Draft) && original &&
            state is SetupState.Continue or SetupState.Waiting or SetupState.Draft;
        if (!install && !open && !resume)
        {
            return new(state, state == SetupState.Continue ? current!.Review : null,
                RetryId: state == SetupState.Unsent ? current?.RetryId : null,
                Draft: state == SetupState.Draft ? current?.Draft : null, Original: original);
        }

        if (!codex.Open(resume ? SetupAction.Resume : action, current))
        {
            return new(state, Notice: "Open Codex on this computer and try again.");
        }

        return new(state, Notice: state switch
        {
            SetupState.Install => "In Codex, choose Install. If the panel didn’t appear, open the Studio Flow folder in Codex and select Plugins → Studio Flow.",
            SetupState.Enable => "Enable Studio Flow in Codex, then come back here.",
            SetupState.Update => "Update Studio Flow from this local folder in Codex, then check again.",
            _ when resume => "If the conversation didn’t appear, open it again below.",
            _ => "Return here after opening Codex."
        });
    }

    // A helper supplies a candidate, never proof. Only the site verifies and saves it.
    public async Task Link(Guid thread, Guid reference, CancellationToken ct)
    {
        using var lease = store.Lock();
        if (thread == Guid.Empty || reference == Guid.Empty || store.Current() is not { Draft: { } draft } current ||
            reference != draft.Id || current.Thread != Guid.Empty && current.Thread != thread ||
            current.PendingThread is Guid reserved && reserved != thread)
        {
            throw new FlowException("Return to the original setup conversation.");
        }

        var candidate = current with { Thread = thread };
        var proof = await codex.Verify(candidate, ct);
        if (proof.State == SetupState.Continue && !string.IsNullOrWhiteSpace(proof.First))
        {
            if (current.Turn is null || current.Later is null && proof.Later is not null)
            {
                store.Save(candidate with { Turn = proof.First, Later = proof.Later, PendingThread = null, PendingTurn = null });
            }

            return;
        }

        // Reserve the original chat while waiting for proof. No preview or registration yet.
        if (current.Turn is null && proof.State == SetupState.Waiting)
        {
            var pending = current with { PendingThread = thread, PendingTurn = proof.First ?? current.PendingTurn };
            if (pending != current)
            {
                store.Save(pending);
            }
        }
        throw new FlowException(proof.State == SetupState.Waiting
            ? "The first reply isn’t available yet. Check again in this conversation."
            : "Return to the original setup conversation, account and Studio Flow folder. Retry there.");
    }

    public async Task Propose(Guid thread, ProjectChoice choice, CancellationToken ct)
    {
        using var lease = store.Lock();
        if (thread == Guid.Empty || store.Current() is not { } current || current.Thread != thread ||
            current is { Draft: not null, Turn: null } ||
            await codex.Inspect(current, ct) != SetupState.Continue)
        {
            throw new FlowException("Return to the original setup conversation on this computer.");
        }

        if (current.Review is { } prior && (prior.Choice.Home != choice.Home || prior.Choice.Key != choice.Key || prior.Choice.Join != choice.Join))
        {
            throw new FlowException("Keep the selected repository and project. Start a separate setup for another project.");
        }

        var review = await Review(choice, ct);
        if (current.Review is null || !SameReview(current.Review, review))
        {
            store.Save(current with { Review = review });
        }
    }

    private static bool SameReview(ProjectReview saved, ProjectReview live) =>
        JsonSerializer.Serialize(live with { Id = saved.Id }) == JsonSerializer.Serialize(saved);

    public async Task<Workspace> Register(Guid reviewId, CancellationToken ct)
    {
        using var lease = store.Lock();
        if (reviewId == Guid.Empty || store.Current() is not { Review: { Selection: not null } review } current ||
            current is { Draft: not null, Turn: null } || review.Id != reviewId || await codex.Inspect(current, ct) != SetupState.Continue)
        {
            throw new FlowException("Check the latest project details in your setup conversation.");
        }

        var live = await Review(review.Choice, ct);
        if (live.Selection is null || !SameReview(review, live))
        {
            throw new FlowException("The account, board or repository changed. Review the project again in Codex.");
        }

        var saved = await register.Handle(live.Selection with { Setup = new(Joined: review.Choice.Join) }, ct);
        store.Save(null);
        return saved;
    }
}
