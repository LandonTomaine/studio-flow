using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Features;

public sealed record ReviewEvidence(string Branch, string Base, Guid Board, string Field, DeliveryPlan Plan, string DemoHash);

// Portable facts only. Run ownership, paths, conversation and activity stay on this machine.
public sealed record DeliveryReceipt(int Story, string Repository, int PullRequest, string Revision,
    string Command, DateTimeOffset TestedAt)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReviewEvidence? Review { get; init; }

    public bool Matches(BoardView board, int feature) =>
        board.Connected && board.Stories(feature).Any(t => t.Id == Story && t.PullRequests.Any(p =>
            p.Number == PullRequest && p.Repository == Repository && p.Status == "active" && p.Revision == Revision));

    public static DeliveryReceipt[] ForHandoff(Workspace project, int feature, BoardView live,
        IEnumerable<ReviewedStory> stories, DeliveryReceipt[] shared, IReadOnlyList<Run> local)
    {
        var results = new List<DeliveryReceipt>();
        foreach (var story in stories)
        {
            var target = project.Map.Targets.SingleOrDefault(t => t.Name == story.Target)
                ?? throw new FlowException($"Review the target for story {story.Id}.");
            var run = local.LastOrDefault(r => r.Project == project.Key && r.Feature == feature && r.Story == story.Id);
            var proof = shared.SingleOrDefault(r => r.Story == story.Id);
            if (run is not null)
            {
                if (run.Stage != Stage.Watching || run.Held || run.ReviewerLocked || run.AwaitingPermission || run.PollError is not null
                    || run.ActiveTurn is not null || run.Dispatch is not null || !run.Linked || !run.TestedHead || run.Pending.Length > 0
                    || run.Pr is not { Status: "active" } pr || run.Tested is not { Passed: true } tested
                    || run.Policy is not null && (!run.VerifiedHandoff || run.Policy.Plan != target.Delivery)
                    || run.Target != story.Target || run.ScopeHash != story.ScopeHash || run.Remote != target.Remote)
                    throw new FlowException($"Verify the linked PR and clean tested revision for story {story.Id} first.");
                proof = new(story.Id, pr.Repository, pr.Number, tested.Revision, tested.Command, tested.At)
                {
                    Review = run.Policy is { } policy ? new(run.Branch, run.Base, policy.Board, policy.Field,
                        policy.Plan, Digest.Of(run.Checks!.Demo!)) : null
                };
            }
            if (proof is null || proof.Command != target.Validate || !proof.Matches(live, feature))
                throw new FlowException($"The tested revision and open PR must match the current link for story {story.Id}.");
            results.Add(proof);
        }
        return results.ToArray();
    }
}
