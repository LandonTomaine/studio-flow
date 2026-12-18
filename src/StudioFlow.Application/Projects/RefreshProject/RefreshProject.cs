using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Features;

namespace StudioFlow.Application.Projects.RefreshProject;

public sealed record ProjectReview(Workspace Current, ProjectMap Proposal, string Stamp)
{
    public string SuggestedPath(Target target) => Current.Map.Targets.Any(t => t.Name == target.Name && t.Remote == target.Remote)
        ? Current.TargetPath(target.Name) : target.Remote == Current.Map.HomeRemote ? Current.Home : "";
}

// Registration can precede bootstrap. Never silently adopt a newly shared target or command.
public sealed class RefreshProject(IProjects projects, RegisterProject.RegisterProject register, IRuns runs)
{
    public ProjectReview Preview(string key)
    {
        var current = projects.Get(key);
        var map = projects.Shared(current.Home, key);
        RegisterProject.RegisterProject.CheckMap(map);
        if (map.Key != key || map.HomeRemote != current.Map.HomeRemote ||
            map.Scope.Organization != current.Map.Scope.Organization || map.Scope.Project != current.Map.Scope.Project)
        {
            throw new FlowException("The shared project identity has changed. Check the Home Repo and Azure DevOps project.");
        }

        return new(current, map, Digest.Of(JsonSerializer.Serialize(current), JsonSerializer.Serialize(map)));
    }

    internal async Task Handle(string key, string stamp, Dictionary<string, string> paths, FinishSetup.ProjectProgress setup, CancellationToken ct)
    {
        var review = Preview(key);
        if (review.Stamp != stamp)
        {
            throw new FlowException("The project map changed. Review the updated values before saving.");
        }

        var candidate = new Workspace(review.Proposal, review.Current.Home, paths) { Setup = setup, Tracking = review.Current.Tracking };
        await register.CheckPaths(candidate, ct);
        foreach (var run in runs.List().Where(r => r.Project == key && r.Stage != Stage.Closed))
        {
            var prior = review.Current.Map.Targets.SingleOrDefault(t => t.Name == run.Target);
            var proposed = candidate.Map.Targets.SingleOrDefault(t => t.Name == run.Target);
            // Adding a plan for future queues cannot authorize writes on a V1 run.
            if (prior is null || proposed is null || prior != (run.Policy is null ? proposed with { Delivery = prior.Delivery } : proposed) ||
                candidate.TargetPath(run.Target) != review.Current.TargetPath(run.Target) ||
                candidate.Map.Scope != review.Current.Map.Scope || candidate.Map.Trunk != review.Current.Map.Trunk)
            {
                throw new FlowException($"Story #{run.Story} still uses this target and board. Keep its current mapping while this run is open.");
            }
        }
        if (Preview(key).Stamp != stamp)
        {
            throw new FlowException("Settings changed while checking origins. Review again.");
        }

        projects.Update(review.Current, candidate);
    }
}
