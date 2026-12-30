using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Features.CheckDelivery;

// An explicit test command in the delivery checkout. Approval and staging never execute repo code.
public sealed class CheckDelivery(IFeatureFiles files, ITeamBoard board, IDeliveryRepository repository, IRuns runs, TimeProvider clock)
{
    public async Task<DeliveryReceipt> Handle(Workspace project, int feature, int story, int pr, string revision,
        string folder, string[] commands, CancellationToken ct)
    {
        var view = await new ReadFeature.ReadFeature(files).Handle(project, feature, ct);
        var reviewed = view.Files.Shared?.Stories.SingleOrDefault(s => s.Id == story);
        if (reviewed is null || !view.Shared || view.Changed || !view.Verified("4.2") ||
            project.Map.Targets.SingleOrDefault(t => t.Name == reviewed.Target) is not { Delivery: { } plan } target)
        {
            throw new FlowException("Verify the reviewed ticket and target on the shared Feature checkpoint.");
        }

        string[] expected = plan.Full is { } full && full != target.Validate ? [target.Validate, full] : [target.Validate];
        if (!commands.SequenceEqual(expected))
        {
            throw new FlowException("Specify the exact fast and any distinct full local check configured for this target.");
        }

        var snapshot = await board.Read(project.Map.Scope, ct);
        var live = new BoardView(snapshot);
        var ticket = live.Stories(feature).SingleOrDefault(t => t.Id == story);
        if (live.Feature(feature) is not { } parent || ProjectMembership.TagIssue(project.Key, parent) is not null ||
            ticket is null || ProjectMembership.TagIssue(project.Key, ticket) is not null || Digest.Story(ticket) != reviewed.ScopeHash ||
            revision.Length is not (40 or 64) || !revision.All(char.IsAsciiHexDigit) || revision.All(c => c == '0') ||
            ticket.PullRequests.Where(p => p.Number == pr && p.Status is "active" or "completed" && p.Revision == revision).ToArray() is not [var link])
        {
            throw new FlowException("Check the approved ticket, linked PR and exact source commit.");
        }

        var run = runs.List().LastOrDefault(r => r.Project == project.Key && r.Feature == feature && r.Story == story);
        if (run is not null)
        {
            DeliveryReceipt.RequireReady(project, reviewed, target, run, snapshot.Definition);
            if (run.Merged && (run.Pr!.Number != pr || run.Pr.Revision != revision))
            {
                throw new FlowException("Use the PR and tested commit merged for this run.");
            }
        }

        var pending = new DeliveryCheck(run?.Id, reviewed.ScopeHash, target.Remote, null);
        files.SaveCheck(project, feature, story, pending);
        var branch = await repository.TestDelivery(project, target, run, folder, pr, revision, ct);
        var page = await repository.Review(project, new(target.Remote, branch, target.Branch, story, pr, revision, plan)
        { CurrentDemo = true }, ct);
        if (!(link.Status == "completed" ? page.Merged : page.Active) || page.Revision != revision || page.Checks is not { Linked: true, Demo: { } demo } checks ||
            checks.Revision != revision || !PrChecks.ValidLink(demo))
        {
            throw new FlowException("Verify the current PR head, ticket link and single Demo link before handoff.");
        }

        var receipt = new DeliveryReceipt(story, link.Repository, pr, revision, target.Validate, clock.GetUtcNow())
        {
            Review = new(branch, target.Branch, snapshot.Definition.Id, snapshot.Definition.Field, plan, Digest.Of(demo))
            { CurrentDemo = true }
        };
        files.SaveCheck(project, feature, story, pending with { Passed = receipt });
        return receipt;
    }
}
