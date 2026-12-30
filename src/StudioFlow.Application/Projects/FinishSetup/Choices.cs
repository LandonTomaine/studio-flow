namespace StudioFlow.Application.Projects.FinishSetup;

public sealed partial class FinishSetup
{
    public async Task<SetupStatus> Inspect(string key, string stamp, string contextPlan, CancellationToken ct)
    {
        var state = Confirm(key, stamp);
        if (string.IsNullOrWhiteSpace(contextPlan))
        {
            throw new FlowException("Record the approved drafts or confirm the team is keeping its current docs.");
        }

        if (state.Step != "2" || state.Locate)
        {
            throw new FlowException("Use the current step and the confirmed local folders.");
        }

        var current = state.Project;
        var progress = current.Setup ?? new();
        await register.CheckPaths(current, ct);
        List<RepoSetup> repos = [];
        foreach (var target in current.Map.Targets)
        {
            var folder = current.TargetPath(target.Name);
            var inspection = await checks.Inspect(folder, ct);
            // A previously saved selection is a fact. A discovery is only a suggestion.
            var fast = DeliveryPlan.Plain(target.Validate) ? target.Validate : null;
            repos.Add(new(target.Name, inspection, fast, Full: target.Delivery,
                Push: inspection.HasHook ? HookChoice.Existing : HookChoice.Optional,
                Workflow: progress.Joined && !string.IsNullOrWhiteSpace(target.Workflow) ? target.Workflow : null,
                QualityPlan: progress.Joined ? "keep" : null));
        }
        return Record(current, progress with { ContextPlan = contextPlan.Trim(), Repos = repos.ToArray() });
    }

    // Read the matching branch policies before offering the full-check choice. Failure is not proof of no CI.
    public async Task<SetupStatus> Policies(string key, string name, CancellationToken ct)
    {
        var state = Status(key);
        var project = state.Project;
        if (state.Step is not ("3" or "5.2") || project.Setup?.Repos is not { } repos ||
            repos.SingleOrDefault(r => r.Name == name) is not { Full: null } repo)
        {
            throw new FlowException("Review the PR checks during the inventory or full-check step.");
        }

        var target = project.Map.Targets.Single(t => t.Name == name);
        try
        {
            await register.CheckPaths(project, ct);
            var ids = await policies.Required(project.Map.Scope, target, ct);
            return Replace(project, repo with { Policies = ids });
        }
        catch (FlowException e)
        {
            Replace(project, repo with { Policies = null }, e.Message);
            throw;
        }
    }

    public SetupStatus Decide(string key, string stamp, string name, string choice, string value)
    {
        var state = Confirm(key, stamp);
        var project = state.Project;
        var repo = project.Setup?.Repos?.SingleOrDefault(r => r.Name == name)
            ?? throw new FlowException("Inspect the registered code repos first.");
        if (choice is "hook" or "push-hook" && value is "skip" or "request" &&
            (state.Step is "4" or "5.1" || repo.Fast is not null))
        {
            var current = choice == "hook" ? repo.Hook : repo.Push;
            if (current is HookChoice.Verified or HookChoice.Existing or HookChoice.Installed)
            {
                throw new FlowException("Keep the existing hook. Review its configuration before changing it.");
            }

            var selected = value == "skip" ? HookChoice.Skipped : HookChoice.Requested;
            return Replace(project, choice == "hook" ? repo with { Hook = selected } : repo with { Push = selected }, project.Setup?.Blocker);
        }
        if (state.Step == "3" && choice == "review-checks" && value == "acknowledged" && !repo.ExistingChecksReviewed)
        {
            return Replace(project, repo with { ExistingChecksReviewed = true }, project.Setup?.Blocker);
        }

        if (state.Step == "4" && choice == "plan-improvements" && repo.QualityPlan is null &&
            (value == "keep" || value == "changes" && project.Setup?.Joined != true))
        {
            return Replace(project, repo with { QualityPlan = value });
        }

        if (choice == "quality" && state.Complete &&
            state.Coverage.SingleOrDefault(c => c.Target == name) is { Pending: true, Stamp: { } file } && value == file)
        {
            return Replace(project, repo with { QualityStamp = file });
        }

        if (choice == "reconsider" && !project.Setup!.Joined && state.Step != "done" && value is "fast" or "full" or "workflow")
        {
            var revised = repo with { Workflow = null, Proof = null };
            if (value != "workflow")
            {
                revised = revised with { Full = null, Policies = null };
            }

            if (value == "fast")
            {
                revised = revised with { Fast = null, Hook = HookChoice.Optional, Push = repo.Inspection.HasHook ? HookChoice.Existing : HookChoice.Optional };
            }

            return Record(project, project.Setup with
            {
                Reviewed = null,
                Saved = false,
                Blocker = null,
                Repos = project.Setup.Repos!.Select(r => r.Name == name ? revised : r with { Proof = null }).ToArray()
            });
        }
        if (project.Setup!.Joined)
        {
            throw new FlowException("Ask the team to finish its shared settings. Joining never changes them.");
        }

        var next = (state.Step, choice) switch
        {
            ("5.1", "fast") when repo.Fast is null && DeliveryPlan.Plain(value) => repo with { Fast = value },
            ("5.2", "local") when repo.Full is null && repo.Policies is { Length: 0 } && DeliveryPlan.Plain(value) =>
                repo with { Full = new(Full: value) },
            ("5.2", "ci") when repo.Full is null && repo.Policies is { Length: > 0 } ids &&
                new DeliveryPlan(Builds: value).Definitions().Order().SequenceEqual(ids.Order()) =>
                repo with { Full = new(Builds: value) },
            ("6.1", "workflow") when repo.Workflow is null && RegisterProject.RegisterProject.SafeRelative(value) &&
                value.EndsWith(".md", StringComparison.OrdinalIgnoreCase) => repo with { Workflow = value },
            _ => throw new FlowException("Use only the current decision, a matching repo and the choice the developer confirmed.")
        };
        return Replace(project, next);
    }

    public async Task<SetupStatus> Reviewed(string key, string stamp, CancellationToken ct)
    {
        var state = Confirm(key, stamp);
        var project = state.Project;
        if (state.Step != "6.2" || state.Review is null || state.Inputs is null)
        {
            throw new FlowException(state.Problem ?? "Review the agreed Home Repo settings and instructions before saving.");
        }

        await ValidateSettings(project with { Map = state.Review.Proposal }, ct);
        Confirm(key, stamp);
        var progress = project.Setup!;
        return Record(project, progress with
        {
            Reviewed = state.Inputs,
            Saved = false,
            Blocker = null,
            Repos = progress.Repos!.Select(r => r with
            {
                Proof = null,
                QualityStamp = state.Coverage.SingleOrDefault(c => c.Target == r.Name)?.Stamp
            }).ToArray()
        });
    }

    public CompletionPlan PreviewCompletion(string key, string name, string stamp)
    {
        var state = Confirm(key, stamp);
        if (!state.Complete || state.Project.Setup?.Repos?.SingleOrDefault(r => r.Name == name)?.Hook != HookChoice.Requested)
        {
            throw new FlowException("First opt in to a Codex completion check and verify this project.");
        }

        return checks.PreviewCompletion();
    }

    public SetupStatus InstallCompletion(string key, string name, string stamp, string reviewed)
    {
        var preview = PreviewCompletion(key, name, stamp);
        if (preview.Stamp != reviewed)
        {
            throw new FlowException("Review the current Codex hook and its location first.");
        }

        var project = Confirm(key, stamp).Project;
        checks.InstallCompletion(reviewed);
        var repo = project.Setup!.Repos!.Single(r => r.Name == name);
        return Replace(project, repo with { Hook = HookChoice.Installed });
    }

    public async Task<SetupStatus> InstallPush(string key, string name, string stamp, string command, string? fix, CancellationToken ct)
    {
        var state = Confirm(key, stamp);
        var current = state.Project;
        if (state.Step is not ("6.4" or "done") || current.Setup?.Repos?.SingleOrDefault(r => r.Name == name)
            is not { Push: HookChoice.Requested } repo || command != repo.Fast || state.Review is null ||
            fix is not null && !DeliveryPlan.Plain(fix))
        {
            throw new FlowException("Keep the current hooks. Installation needs the saved map and explicit approval of the fast check.");
        }

        await register.CheckPaths(current, ct);
        var target = current.Map.Targets.Single(t => t.Name == name);
        await checks.InstallPush(current.TargetPath(name), Path.Join(current.Home, state.MapFile), target, fix, ct);
        return Replace(current, repo with { Push = HookChoice.Verified }, current.Setup.Blocker);
    }

    public async Task<SetupStatus> Verify(string key, string name, string stamp, string[] commands, CancellationToken ct)
    {
        var state = Confirm(key, stamp);
        var project = state.Project;
        if (state.Step != "6.4" || state.Inputs is null || state.Review is null ||
            project.Setup?.Repos?.SingleOrDefault(r => r.Name == name) is not { Proof: null } repo)
        {
            throw new FlowException("Save the reviewed settings first, then verify an unchecked repo.");
        }

        var target = project.Map.Targets.Single(t => t.Name == name);
        string[] agreed = target.Delivery?.Full is string full && full != target.Validate
            ? [target.Validate, full] : [target.Validate];
        if (!commands.SequenceEqual(agreed))
        {
            throw new FlowException("Confirm the exact saved test commands, in order.");
        }

        try
        {
            await ValidateSettings(project, ct);
            var ids = await policies.Required(project.Map.Scope, target, ct);
            if (!target.Delivery!.Definitions().Order().SequenceEqual(ids.Order()))
            {
                throw new FlowException("The required PR checks differ. Confirm this repo’s full checks again.");
            }

            var proof = await checks.Verify(project.TargetPath(name), target, state.Inputs, ct);
            if (proof.Inputs != state.Inputs || proof.Fast <= 0 || target.Delivery.Full is not null && proof.Full is not > 0)
            {
                throw new FlowException("No passing tests were confirmed. Check the test command and its summary.");
            }

            Confirm(key, stamp);
            return Replace(project, repo with { Proof = proof });
        }
        catch (FlowException e)
        {
            Replace(project, repo, e.Message);
            throw;
        }
    }

    private SetupStatus Confirm(string key, string stamp)
    {
        var state = Status(key);
        return state.Stamp == stamp ? state : throw new FlowException("Setup changed. Read the current step and confirm the new details.");
    }

    private SetupStatus Replace(Workspace project, RepoSetup next, string? problem = null) =>
        Record(project, project.Setup! with
        {
            Blocker = problem,
            Repos = project.Setup.Repos!.Select(r => r.Name == next.Name ? next : r).ToArray()
        });

    private SetupStatus Record(Workspace project, ProjectProgress progress)
    {
        projects.Update(project, project with { Setup = progress });
        return Status(project.Key);
    }
}
