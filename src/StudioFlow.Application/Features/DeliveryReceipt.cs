using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Features;

public sealed record ReviewEvidence(string Branch, string Base, Guid Board, string Field, DeliveryPlan Plan, string DemoHash)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CurrentDemo { get; init; }
}

// Local only. An incomplete retry invalidates the previous passing check.
public sealed record DeliveryCheck(Guid? Run, string ScopeHash, string Remote, DeliveryReceipt? Passed);

// Portable facts only. Run ownership, paths, conversation and activity stay on this machine.
public sealed record DeliveryReceipt(int Story, string Repository, int PullRequest, string Revision,
    string Command, DateTimeOffset TestedAt)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReviewEvidence? Review { get; init; }

    public bool Matches(BoardView board, int feature) =>
        board.Connected && board.Stories(feature).Any(t => t.Id == Story && t.PullRequests.Any(p =>
            p.Number == PullRequest && p.Repository == Repository && p.Revision == Revision &&
            p.Status == (Review?.CurrentDemo == true ? "completed" : "active")));

    public static DeliveryReceipt[] ForHandoff(Workspace project, int feature, BoardView live,
        IEnumerable<ReviewedStory> stories, DeliveryReceipt[] shared, IReadOnlyList<Run> local, IFeatureFiles? files = null)
    {
        if (!live.Connected || live.Snapshot is null)
        {
            throw new FlowException("Check the live board before handoff.");
        }

        var results = new List<DeliveryReceipt>();
        foreach (var story in stories)
        {
            var target = project.Map.Targets.SingleOrDefault(t => t.Name == story.Target)
                ?? throw new FlowException($"Review the target for story {story.Id}.");
            var run = local.LastOrDefault(r => r.Project == project.Key && r.Feature == feature && r.Story == story.Id);
            var proof = shared.SingleOrDefault(r => r.Story == story.Id);
            if (run is { CodexDelivery: false })
            {
                if (run.Stage != Stage.Watching || run.Held || run.ReviewerLocked || run.AwaitingPermission || run.PollError is not null
                    || run.ActiveTurn is not null || run.Dispatch is not null || !run.Linked || !run.TestedHead || run.Pending.Length > 0
                    || run.Pr is not { Status: "active" } pr || run.Tested is not { Passed: true } tested
                    || run.Policy is not null && (!run.VerifiedHandoff || run.Policy.Plan != target.Delivery)
                    || run.Target != story.Target || run.ScopeHash != story.ScopeHash || run.Remote != target.Remote)
                {
                    throw new FlowException($"Verify the linked PR and clean tested revision for story {story.Id} first.");
                }

                proof = new(story.Id, pr.Repository, pr.Number, tested.Revision, tested.Command, tested.At)
                {
                    Review = run.Policy is { } policy ? new(run.Branch, run.Base, policy.Board, policy.Field,
                        policy.Plan, Digest.Of(run.Checks!.Demo!)) : null
                };
            }
            else
            {
                var check = files?.Checked(project, feature, story.Id);
                if (run is not null)
                {
                    RequireReady(project, story, target, run, live.Snapshot.Definition);
                    if (run.Stage != Stage.Closed)
                    {
                        throw new FlowException($"Wait for all required PRs to merge for story {story.Id}.");
                    }
                }

                if (check is not null || run is not null)
                {
                    if (check is null || check.Run != run?.Id || check.ScopeHash != story.ScopeHash || check.Remote != target.Remote ||
                        check.Passed is not { Review.CurrentDemo: true } tested || tested.Story != story.Id ||
                        run is not null && tested.TestedAt < run.Created ||
                        run is { Merged: true } && (tested.PullRequest != run.Pr!.Number || tested.Revision != run.Pr.Revision))
                    {
                        throw new FlowException($"Run check-delivery for the current PR and tested commit of story {story.Id}.");
                    }

                    proof = tested;
                }
            }
            if (proof is null || proof.Command != target.Validate || !proof.Matches(live, feature))
            {
                throw new FlowException($"Verify the linked PR, tested revision and merge status for story {story.Id}.");
            }

            results.Add(proof);
        }
        return results.ToArray();
    }

    internal static void RequireReady(Workspace project, ReviewedStory story, Target target, Run run, BoardDefinition board)
    {
        var ready = run.CodexReport == DeliveryReport.Ready && (run.WaitingForDelivery || run.Stage == Stage.Closed);
        if (!run.CodexDelivery || !ready && !run.Merged || run.Held ||
            run.ReviewerLocked || run.UnconfirmedTurn || run.AwaitingPermission || run.PermissionStopped || run.ThreadUncertain ||
            run.ActiveTurn is not null || run.Dispatch is not null || run.Blocker is not null || run.Pending.Length > 0 ||
            run.Thread is null || run.Thread == Guid.Empty || run.Interruption == Interruption.Pending ||
            run.Target != story.Target || run.ScopeHash != story.ScopeHash || run.Remote != target.Remote ||
            run.Base != target.Branch || run.Validate != target.Validate || run.Policy is not { } policy ||
            policy.Scope != project.Map.Scope || policy.Plan != target.Delivery || !policy.Matches(board))
        {
            throw new FlowException($"Finish the current run and verify the approved scope of story {story.Id}.");
        }
    }
}
