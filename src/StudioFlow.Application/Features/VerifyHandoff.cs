using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Features;

// Review, checks and board position can change even when the commit has not.
// Query again at both human approval and staging, including on a second checkout.
public sealed class VerifyHandoff(ITeamBoard board, IDeliveryRepository repository, IRuns runs, TimeProvider clock,
    IFeatureFiles files)
{
    public async Task Handle(Workspace project, Checkpoint checkpoint, BoardView live, CancellationToken ct)
    {
        var scope = project.Map.Scope;
        foreach (var proof in checkpoint.Deliveries)
        {
            if (proof.Review is not { } review)
            {
                continue; // Historical V1 receipt.
            }

            var story = checkpoint.Stories.Single(s => s.Id == proof.Story);
            var target = project.Map.Targets.SingleOrDefault(t => t.Name == story.Target);
            if (target is null || target.Delivery != review.Plan || target.Branch != review.Base || target.Validate != proof.Command)
            {
                throw new FlowException($"Verify the configured target and required checks for story {story.Id}.");
            }

            var query = new ReviewTarget(target.Remote, review.Branch, review.Base, story.Id,
                proof.PullRequest, proof.Revision, review.Plan)
            { CurrentDemo = review.CurrentDemo };
            var page = await repository.Review(project, query, ct);
            if (!(review.CurrentDemo ? page.Merged : page.Active) || page.Revision != proof.Revision || page.Checks is not { } checks ||
                checks.Revision != proof.Revision || !checks.Complete(review.Plan) ||
                Digest.Of(checks.Demo!) != review.DemoHash || page.Comments.Any(c => !c.Deleted && !c.System && !c.Own))
            {
                throw new FlowException($"Recheck the current PR, review, checks and linked evidence for story {story.Id}.");
            }

            var position = await board.Position(scope, story.Id, ct);
            var result = CheckPosition.Evaluate(scope, checkpoint.Feature, story.Id, position, clock.GetUtcNow());
            if (!result.Allowed || position.Board.Id != review.Board || position.Board.Field != review.Field ||
                position.Story.Column == "Build" || Digest.Story(position.Story) != story.ScopeHash ||
                ProjectMembership.TagIssue(project.Key, position.Story) is not null)
            {
                throw new FlowException($"Verify the handoff column and approved scope of story {story.Id}.");
            }
        }
        var current = DeliveryReceipt.ForHandoff(project, checkpoint.Feature, live, checkpoint.Stories,
            checkpoint.Deliveries, runs.List(), files);
        if (!current.SequenceEqual(checkpoint.Deliveries))
        {
            throw new FlowException("The recorded delivery changed. Review the current evidence before sharing.");
        }
    }
}
