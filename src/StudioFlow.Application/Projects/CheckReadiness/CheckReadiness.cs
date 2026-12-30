namespace StudioFlow.Application.Projects.CheckReadiness;

public sealed class CheckReadiness(ICheckout checkout, IProjects? projects = null, FinishSetup.IRepoChecks? repoChecks = null)
{
    public async Task<Readiness> Handle(Workspace project, string name, CancellationToken ct, bool legacy = false)
    {
        var checks = await Settings(project, name, ct, legacy);
        if (legacy || project.Setup is null || !checks.Ready)
        {
            return checks;
        }

        if (!project.Setup.Verified(name) || projects is null || repoChecks is null)
        {
            return new(["Verify this repo’s checks before queueing."]) { SetupStep = project.Setup.Next() };
        }

        try
        {
            var map = projects.Shared(project.Home, project.Key);
            RegisterProject.RegisterProject.CheckMap(map);
            if (System.Text.Json.JsonSerializer.Serialize(map) != System.Text.Json.JsonSerializer.Serialize(project.Map))
            {
                return new(["The Home Repo settings changed. Review the new settings before queueing."]) { SetupStep = "6.3" };
            }

            var target = map.Targets.Single(t => t.Name == name);
            _ = repoChecks.Instructions(project.TargetPath(name), target.Workflow);
            return checks;
        }
        catch (FlowException e)
        {
            return new([e.Message]) { SetupStep = "6.2" };
        }
    }

    internal async Task<Readiness> Settings(Workspace project, string name, CancellationToken ct, bool legacy = false)
    {
        var target = project.Map.Targets.SingleOrDefault(t => t.Name == name);
        if (target is null)
        {
            return new(["Choose one configured target repo."]);
        }

        var path = project.TargetPath(name);
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(path))
        {
            return new(["Choose the local code folder."]);
        }

        try
        {
            // Recheck saved registrations without preventing other projects from opening.
            project.Map.Scope.RepositoryName(project.Map.HomeRemote);
            project.Map.Scope.RepositoryName(target.Remote);
            if (await checkout.Origin(project.Home, ct) != project.Map.HomeRemote)
            {
                missing.Add("Check the Home Repo address. It changed.");
            }

            if (await checkout.Origin(path, ct) != target.Remote)
            {
                missing.Add("Choose the folder that matches this code repo.");
            }
        }
        catch (FlowException ex)
        {
            missing.Add(ex.Message);
        }
        string? missingFile = null;
        if (string.IsNullOrWhiteSpace(target.Workflow))
        {
            missing.Add("Choose the file with delivery instructions.");
        }
        else if (!checkout.HasFile(path, target.Workflow))
        {
            missing.Add("Add instructions for working in this repo.");
            missingFile = target.Workflow;
        }
        if (string.IsNullOrWhiteSpace(target.Validate))
        {
            missing.Add("Choose a quick test command.");
        }
        else if (!checkout.CanRun(path, target.Validate))
        {
            missing.Add($"Cannot run {target.Validate}. Check the test command.");
        }

        if (!legacy)
        {
            if (target.Delivery is not { } plan)
            {
                missing.Add("Choose where full checks run (pull requests or locally).");
            }
            else
            {
                try
                {
                    _ = plan.Definitions();
                }
                catch (FlowException e)
                {
                    missing.Add(e.Message);
                }
                if (!string.IsNullOrWhiteSpace(target.Validate) && !DeliveryPlan.Plain(target.Validate))
                {
                    missing.Add("Use one simple command for quick tests.");
                }

                if (plan.Full is { } full && (!DeliveryPlan.Plain(full) || !checkout.CanRun(path, full)))
                {
                    missing.Add("Check the full test command. It must run on its own.");
                }
            }
        }
        return new(missing.ToArray()) { MissingFile = missingFile };
    }
}
