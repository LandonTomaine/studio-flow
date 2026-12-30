using System.Text.Json;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects.RefreshProject;

namespace StudioFlow.Application.Projects.FinishSetup;

// The registration owns local progress. Nothing here writes a checkout, opens a chat or publishes a map.
public sealed partial class FinishSetup(IProjects projects, RegisterProject.RegisterProject register,
    RefreshProject.RefreshProject refresh, CheckReadiness.CheckReadiness readiness, IRepoChecks checks, IBuildPolicies policies)
{
    public SetupStatus Status(string key)
    {
        var project = projects.Get(key);
        var progress = project.Setup ?? new();
        var step = progress.Next();
        var stamp = Digest.Of(JsonSerializer.Serialize(project));
        bool locate = project.Map.Targets.Any(t => string.IsNullOrWhiteSpace(project.TargetPath(t.Name)));
        var plan = Planned(project, progress);
        ProjectReview? review = null;
        string? inputs = null;
        string? problem = progress.Blocker;
        bool checkShared = progress.Joined || step == "done" || project.Setup is null ||
            progress.Repos is null && project.Map.Targets.All(t => t.Delivery is not null);
        if (locate || plan is not null || checkShared)
        {
            try
            {
                var candidate = refresh.Preview(key);
                if (JsonSerializer.Serialize(candidate.Current) != JsonSerializer.Serialize(project))
                {
                    throw new FlowException("The project changed. Check setup again.");
                }

                if (checkShared && !SameMap(candidate.Proposal, project.Map))
                {
                    return new(project, "6.3", Digest.Of(stamp, candidate.Stamp), null, candidate, null, null, false, Import: true);
                }

                if (!locate && plan is not null)
                {
                    if (!SameMap(candidate.Proposal, plan!))
                    {
                        throw new FlowException("The Home Repo settings differ from the agreed choices. Compare them in Codex.");
                    }

                    inputs = Inputs(project, candidate.Proposal, checks);
                    // An exact file review binds the initial save, not future edits to team instructions.
                    if (progress.Saved)
                    {
                        inputs = progress.Reviewed;
                    }
                    else if (progress.Reviewed is not null && progress.Reviewed != inputs)
                    {
                        step = "6.2";
                        problem = "The instructions changed. Review the new files in Codex.";
                    }
                }
                if (locate || plan is not null)
                {
                    review = candidate;
                }

                stamp = Digest.Of(stamp, candidate.Stamp, inputs ?? "");
            }
            catch (FlowException e) when (step == "6.2" && !locate && !progress.Joined && progress.Reviewed is null &&
                e.MissingFile == $"{project.Key}.json")
            {
                // The first settings file is part of the proposal. There is nothing to save until it exists.
            }
            catch (FlowException e)
            {
                if (step is "6.3" or "6.4" or "done")
                {
                    step = "6.2";
                }

                if (locate || plan is not null || progress.Joined)
                {
                    problem = e.Message;
                }
            }
        }
        if (locate)
        {
            step = "1";
        }

        var coverage = project.Map.Targets.Select(t => progress.Repos?.SingleOrDefault(r => r.Name == t.Name) is { } repo
            && !string.IsNullOrWhiteSpace(project.TargetPath(t.Name))
            ? checks.Coverage(project.TargetPath(t.Name), repo) : Quality.Unreviewed(t.Name)).ToArray();
        if (step == "6.2")
        {
            stamp = Digest.Of([stamp, .. coverage.Select(c => c.Stamp ?? "")]);
        }

        return new(project, step, stamp, plan, review, inputs, problem, locate) { Coverage = coverage };
    }

    private static bool SameMap(ProjectMap left, ProjectMap right) =>
        JsonSerializer.Serialize(left) == JsonSerializer.Serialize(right);

    private static ProjectMap? Planned(Workspace project, ProjectProgress progress)
    {
        if (progress.Repos is not { Length: > 0 } repos ||
            repos.Any(r => r.Fast is null || r.Full is null || r.Workflow is null))
        {
            return null;
        }

        return project.Map with
        {
            Targets = project.Map.Targets.Select(t =>
            {
                var repo = repos.Single(r => r.Name == t.Name);
                return t with { Workflow = repo.Workflow!, Validate = repo.Fast!, Delivery = repo.Full };
            }).ToArray()
        };
    }

    internal static string Inputs(Workspace project, ProjectMap map, IRepoChecks checks) =>
        Digest.Of([JsonSerializer.Serialize(map), project.Home, .. map.Targets.SelectMany(t =>
            new[] { project.TargetPath(t.Name), checks.Instructions(project.TargetPath(t.Name), t.Workflow) })]);

    public async Task Save(string key, string stamp, Dictionary<string, string> paths, CancellationToken ct)
    {
        var state = Status(key);
        if (state.Stamp != stamp || !state.CanSave || state.Review is not { } review)
        {
            throw new FlowException("Setup or the Home Repo map changed. Review the current step before saving.");
        }

        var current = state.Project;
        var progress = current.Setup ?? new();
        if (state.Import)
        {
            await refresh.Handle(key, review.Stamp, paths, new(Joined: progress.Joined), ct);
            return;
        }
        foreach (var t in current.Map.Targets)
        {
            var original = current.TargetPath(t.Name);
            if (string.IsNullOrWhiteSpace(original))
            {
                if (!paths.TryGetValue(t.Name, out var selected) || string.IsNullOrWhiteSpace(selected))
                {
                    throw new FlowException("Choose the missing code checkout.");
                }
            }
            else if (!paths.TryGetValue(t.Name, out var supplied) || original != supplied)
            {
                throw new FlowException("Use the exact checkout reviewed in Project Setup.");
            }
        }
        if (!state.Locate)
        {
            await ValidateSettings(current with { Map = review.Proposal }, ct);
            if (Inputs(current, review.Proposal, checks) != progress.Reviewed)
            {
                throw new FlowException("The reviewed instructions changed. Review again.");
            }

            progress = progress with { Saved = true, Blocker = null };
        }
        await refresh.Handle(key, review.Stamp, paths, progress, ct);
    }

    private async Task ValidateSettings(Workspace project, CancellationToken ct)
    {
        await register.CheckPaths(project, ct);
        foreach (var target in project.Map.Targets)
        {
            var check = await readiness.Settings(project, target.Name, ct);
            if (!check.Ready)
            {
                throw new FlowException(check.Message);
            }
        }
    }
}
