using Registration = StudioFlow.Application.Projects.RegisterProject.RegisterProject;

namespace StudioFlow.Application.Projects.BootstrapProject;

public sealed record SetupProof(string Account, string Identity, Dictionary<string, string> Branches);

public sealed partial class BootstrapProject
{
    private async Task<ProjectReview> Review(ProjectChoice choice, CancellationToken ct)
    {
        register.CheckAvailable(Registration.ValidKey(choice.Key));
        CheckFolder(choice.Home);
        var paths = choice.Code is null ? [] : new Dictionary<string, string>(choice.Code);
        foreach (var (key, path) in paths)
        {
            Registration.ValidKey(key);
            CheckFolder(path);
        }

        var sharedFile = $"studioflow/projects/{choice.Key}.json";
        if (choice.Join)
        {
            if (!checkout.HasFile(choice.Home, sharedFile))
            {
                throw new FlowException("The team’s setup is missing here. Check the Home Repo and project in Codex.");
            }

            if (choice.Scope is not null || choice.Name is not null)
            {
                throw new FlowException("Use the team’s project name and board from the Home Repo.");
            }

            var shared = register.PreviewJoin(choice.Home, choice.Key, paths);
            await register.CheckPaths(shared, ct);
            var map = shared.Map;
            var proof = await access.Inspect(map.Scope, [.. map.Targets.Select(t => t.Remote).Prepend(map.HomeRemote).Distinct()], ct);
            return new(Guid.NewGuid(), choice, proof.Account, proof.Identity, shared);
        }

        if (checkout.HasFile(choice.Home, sharedFile))
        {
            throw new FlowException("This Home Repo already has that project. Join it to use the team’s setup.");
        }

        if (choice.Scope is not { } scope || string.IsNullOrWhiteSpace(choice.Name) || choice.Name.Length > 100)
        {
            throw new FlowException("Confirm the project name and team board in Codex.");
        }

        Registration.CheckScope(scope);
        if (choice.Code is null)
        {
            paths.Add("app", choice.Home);
        }

        if (paths.Count == 0)
        {
            throw new FlowException("Choose at least one code repository.");
        }

        var home = await Origin(choice.Home, ct);
        var origins = new Dictionary<string, string>();
        foreach (var (key, path) in paths)
        {
            origins.Add(key, path == choice.Home ? home : await Origin(path, ct));
        }

        if (origins.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Count)
        {
            throw new FlowException("Two code folders point to the same repository. Select it once.");
        }

        var accessProof = await access.Inspect(scope, [.. origins.Values.Prepend(home).Distinct()], ct);
        var targets = origins.Select(pair => new Target(pair.Key, pair.Value, accessProof.Branches[pair.Value],
            "", "")).ToArray();
        var project = new ProjectMap(1, choice.Key, choice.Name, home, accessProof.Branches[home], scope, targets);
        Registration.CheckMap(project);
        return new(Guid.NewGuid(), choice, accessProof.Account, accessProof.Identity, new(project, choice.Home, paths));
    }

    private void CheckFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal) || path.Any(char.IsControl))
        {
            throw new FlowException("Select the local folder where you cloned the repository.");
        }

        register.CheckProjectFolder(path);
    }

    private async Task<string> Origin(string path, CancellationToken ct)
    {
        try
        {
            return await checkout.Origin(path, ct);
        }
        catch (FlowException)
        {
            throw new FlowException("Check that Git is installed and the selected folder is a clone with an origin.");
        }
    }
}
