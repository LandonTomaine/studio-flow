using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Delivery.QueueStory;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.StoryHandoff;

// Deliberately no generic work-item update or PR mutation port.
public interface IStoryUpdates
{
    Task<bool> HasComment(Scope scope, int story, string marker, CancellationToken ct);
    Task Comment(Scope scope, int story, int rev, string marker, string message, string link, CancellationToken ct);
    Task ToBuild(Scope scope, Position current, CancellationToken ct);
    Task ToValidate(Scope scope, Position current, CancellationToken ct);
}

public sealed partial class StoryHandoff(IRuns runs, ITeamBoard board, IStoryUpdates updates, IDeliveryRepository repository,
    AuthorizeStory authority, TimeProvider clock, int port = 5311)
{
    private DateTimeOffset Now => clock.GetUtcNow();

    public async Task Advance(Workspace project, Run run, CancellationToken ct)
    {
        if (!run.ReadyForHandoff || run.VerifiedHandoff)
        {
            return;
        }

        try
        {
            await authority.Recheck(project, run, ct);
            var proof = await repository.Inspect(project, run, ct);
            if (!DriveRun.DispatchPolicy.CanWatch(run, proof) || proof.Pr?.Number != run.Pr!.Number)
            {
                throw new FlowException("The checkout, story link or PR changed. Verify the original work before handoff.");
            }

            var page = await repository.Review(project, ReviewTarget.From(run), ct);
            if (!page.Active || page.Revision != run.Head || page.Checks is not { } checks ||
                !checks.Complete(run.Policy!.Plan) || checks.Revision != run.Head || checks.Demo != run.Checks?.Demo ||
                WatchReviews.WatchReviews.NewComments(run, page).Length != 0)
            {
                throw new FlowException("The review or checks changed during handoff. Waiting for current evidence.");
            }

            var position = await Read(run, ct);
            if (position.Story.Column != "Build")
            {
                RecordPosition(run, position, "Preserved the current board position.");
                return;
            }
            if (run.Policy.InitialColumn != "Build" || run.Handoff is not null)
            {
                throw new FlowException("The story was returned to Build manually. Review the current board position.");
            }

            var columns = position.Board.Columns;
            var destinations = columns.Where(c => c.Name == "Validate").ToArray();
            if (destinations is not [var target] || target.Id == Guid.Empty ||
                target.UserStoryState != position.Story.State || Array.IndexOf(columns, target) <= Array.FindIndex(columns, c => c.Name == "Build"))
            {
                throw new FlowException("Verify the exact Build → Validate mapping and shared User Story state on this team board.");
            }

            var intent = new BoardIntent(BoardAction.Advance, position.Story.Rev, "Validate", run.Head);
            if (!Reserve(run, intent))
            {
                return;
            }

            await updates.ToValidate(run.Policy.Scope, position, ct);
            await Reconcile(runs.Get(run.Id), ct);
        }
        catch (Exception e) when (Expected(e))
        {
            Fail(run, e);
        }
    }

    // A later manual move must never be reversed, even after the checks turn green again.
    public async Task Refresh(Run run, CancellationToken ct)
    {
        if (!run.VerifiedHandoff)
        {
            return;
        }

        var position = await Read(run, ct);
        if (position.Story.Column == "Build")
        {
            throw new FlowException("The story was returned to Build manually. Confirm the next step with the team.");
        }

        if (run.Handoff!.Column != position.Story.Column || run.Handoff.StoryRev != position.Story.Rev)
        {
            RecordPosition(run, position, "Preserved the current board position.");
        }
    }

    public async Task Reconcile(Run run, CancellationToken ct, bool manual = false)
    {
        if (run.Intent is not { } pending || run.Policy is null || run.Held && !manual)
        {
            return;
        }

        try
        {
            var current = await Read(run, ct);
            if (pending.Action == BoardAction.Comment)
            {
                if (await updates.HasComment(run.Policy.Scope, run.Story, pending.Key, ct))
                {
                    Reported(run, pending.Key);
                    return;
                }
            }
            else if (pending.Source == run.Head && pending.Source == run.Pr?.Revision &&
                current.Story.Rev > pending.Revision && current.Story.Column == "Validate")
            {
                RecordPosition(run, current, "Verified the team's Validate column.");
                return;
            }
            throw new FlowException("The story update is unconfirmed. Inspect Azure DevOps before retrying. No write was repeated.");
        }
        catch (Exception e) when (Expected(e))
        {
            Fail(run, e, readback: true);
        }
    }

    private async Task<Position> Read(Run run, CancellationToken ct)
    {
        var policy = run.Policy!;
        var position = await board.Position(policy.Scope, run.Story, ct);
        var checkedItem = CheckPosition.Evaluate(policy.Scope, run.Feature, run.Story, position, Now);
        if (!checkedItem.Allowed || !policy.Matches(position.Board) || position.Story.Rev <= 0 ||
            Digest.Story(position.Story) != run.ScopeHash)
        {
            throw new FlowException("The board, story scope or position cannot be verified. Check the selected team's User Story.");
        }

        return position;
    }

    private bool Reserve(Run run, BoardIntent intent)
    {
        bool claimed = false;
        var saved = runs.Update(run.Id, current =>
        {
            if (!current.AllowsStoryWrites || current.Purpose != run.Purpose ||
                current.Held || current.ReviewerLocked || current.Intent is not null || current.Head != run.Head ||
                current.Stage != run.Stage || current.Policy != run.Policy || current.BoardMessage != run.BoardMessage)
            {
                return current;
            }

            if (intent.Action == BoardAction.Advance ? !current.ReadyForHandoff || current.VerifiedHandoff :
                current.Blocker != run.Blocker || current.Reported.Contains(intent.Key))
            {
                return current;
            }

            claimed = true;
            return current with { Intent = intent };
        });
        if (!claimed || saved.Intent != intent)
        {
            return false;
        }

        var latest = runs.Get(run.Id);
        if (!latest.Held && !latest.ReviewerLocked && latest.Intent == intent &&
            latest.Purpose == run.Purpose && latest.AllowsStoryWrites)
        {
            return true;
        }

        runs.Update(run.Id, r => r.Intent == intent ? r with { Intent = null } : r);
        return false;
    }

    private void RecordPosition(Run run, Position position, string message) =>
        runs.Update(run.Id, current => current.Head != run.Head || current.Intent != run.Intent || current.Hold != run.Hold ? current :
            (current with
            {
                Handoff = new(run.Head!, position.Story.Column!, position.Story.Rev, Now),
                Intent = null,
                BoardMessage = message
            }).Note(Now, "Board", message));

    private static bool Expected(Exception e) => e is FlowException or IOException or System.Text.Json.JsonException
        or InvalidOperationException or KeyNotFoundException or FormatException or UnauthorizedAccessException;

    private void Fail(Run run, Exception error, bool readback = false) => runs.Update(run.Id, r =>
    {
        string why = error is FlowException ? error.Message : "Check Azure DevOps access and the recorded story update.";
        bool uncertain = r.Intent is not null && (readback || error is not FlowException { Denied: true });
        if (r.Held)
        {
            return r with { BoardMessage = why };
        }

        if (!uncertain && r.Stage == Stage.Watching && error is not FlowException { Denied: true })
        {
            return r with { PollError = why, Checks = null, NextPoll = Now.Add(WatchReviews.WatchReviews.Interval) };
        }

        return (r with
        {
            Intent = uncertain ? r.Intent : null,
            Stage = Stage.Blocked,
            NextPoll = null,
            BoardMessage = why,
            Message = uncertain ? "Verify the pending story update. " + why : r.Message ?? why
        }).Note(Now, "Board", why);
    });
}
