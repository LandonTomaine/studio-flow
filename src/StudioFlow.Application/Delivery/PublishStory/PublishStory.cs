using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Delivery.QueueStory;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.RegisterProject;

namespace StudioFlow.Application.Delivery.PublishStory;

public interface IStoryPublisher
{
    Task Publish(Workspace project, Run run, string proof, Func<Task> confirm, CancellationToken ct);
}

// This operation runs as the original Codex turn's native command. It cannot
// choose a project, remote, branch, revision, account or work item.
public sealed class PublishStory(IRuns runs, IProjects projects, AuthorizeStory authority, IStoryPublisher publisher, TimeProvider clock)
{
    public const string SignIn = "Cannot verify publication access. Check the account signed in to Azure CLI for the project's configured directory and the target repo permissions. Inspect the branch and PR before resuming.";

    public async Task Handle(Guid id, Guid dispatch, Guid thread, string directory, string proof, CancellationToken ct)
    {
        if (!RegisterProject.SafeRelative(proof) || proof.Length > 300 || proof.Contains('\\') ||
            !proof.All(c => char.IsAsciiLetterOrDigit(c) || "/-_. ".Contains(c)))
        {
            throw new FlowException("Choose one committed repo-relative demo or acceptance evidence file.");
        }

        var run = runs.Get(id);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.TrimEndingDirectorySeparator(directory), run.Worktree, comparison) || thread == Guid.Empty ||
            run.Thread != thread || run.Dispatch != dispatch || run.Publisher is not { Length: 64 })
        {
            throw new FlowException("Use only the assigned Studio Flow worktree and its original publication turn.");
        }

        var project = projects.Get(run.Project);
        var turn = run.ActiveTurn;
        void RequireOwner(Run current, bool claimed)
        {
            var beat = runs.Heartbeat();
            var now = clock.GetUtcNow();
            if (beat?.Active != id || beat.Process < 1 || !runs.RunnerOwnsSlot() || beat.At > now.AddSeconds(1) || now - beat.At > TimeSpan.FromSeconds(25) ||
                current.Policy is null || current.ExpectedReviewer == Reviewer.Unknown || current.Thread != thread || current.ThreadUncertain || current.Dispatch != dispatch ||
                string.IsNullOrWhiteSpace(turn) || current.ActiveTurn != turn || current.Intent is not null ||
                current.AwaitingPermission || current.ReviewerMismatch || current.Interruption != Interruption.None ||
                current.Review is { Restored: false } scope && (scope.Thread != thread || scope.Dispatch != dispatch) ||
                current.Settings?.Reviewer is Reviewer chosen && current.ExpectedReviewer != chosen && current.Review is not { Restored: false } ||
                current.Publication is not { AccessDenied: false } grant || grant.Claimed != claimed ||
                !DispatchPolicy.HasPublicationGrant(current))
            {
                throw new FlowException("The original runner, turn or unused publication grant could not be verified. Check the current run.");
            }
        }

        // Claim once under the same local writer lease used by pause and takeover.
        run = runs.Update(id, current =>
        {
            RequireOwner(current, false);
            return current with { Publication = current.Publication! with { Claimed = true } };
        });

        async Task Confirm()
        {
            RequireOwner(runs.Get(id), true);
            await authority.Recheck(project, run, ct);
            RequireOwner(runs.Get(id), true);
        }

        try
        {
            await Confirm();
            await publisher.Publish(project, run, proof, Confirm, ct);
        }
        catch (FlowException e) when (e.Denied)
        {
            runs.Update(id, current => current.Dispatch == dispatch && current.Publication is { } grant
                ? current with { Publication = grant with { AccessDenied = true } } : current);
            throw new FlowException(SignIn, denied: true);
        }
    }
}
