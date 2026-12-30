using System.Text.RegularExpressions;

namespace StudioFlow.Application.Projects.RegisterProject;

public sealed partial class RegisterProject(IProjects projects, ICheckout checkout, string? appFolder = null)
{
    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,47}\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    public static string ValidKey(string key) => key is not null && KeyPattern().IsMatch(key)
        ? key : throw new FlowException("Use a short project or target key with lowercase letters, numbers and hyphens.");

    public static bool SafeRelative(string? path) =>
        !string.IsNullOrWhiteSpace(path) && !path.Contains(':') &&
        !path.Any(char.IsControl) && path.Split('/', '\\').All(x => x is not ("" or "." or "..") && x.TrimEnd(' ', '.') == x);

    public static void CheckMap(ProjectMap map)
    {
        if (map.Schema != 1 || map.Scope is null || string.IsNullOrWhiteSpace(map.Name) || map.Name.Length > 100)
        {
            throw new FlowException("Expected a named Studio Flow project with schema 1.");
        }

        ValidKey(map.Key);
        CheckScope(map.Scope);
        if (!ValidRemote(map.HomeRemote) || !BranchName(map.Trunk))
        {
            throw new FlowException("Supply the exact credential-free Home Repo remote and trunk branch.");
        }

        if (map.Targets is not { Length: > 0 } || map.Targets.Any(t => t is null)
            || map.Targets.Select(t => t.Name).Distinct().Count() != map.Targets.Length)
        {
            throw new FlowException("Supply at least one target and use distinct target names.");
        }

        foreach (var t in map.Targets)
        {
            ValidKey(t.Name);
            _ = t.Delivery?.Definitions();
            if (!ValidRemote(t.Remote) || !BranchName(t.Branch))
            {
                throw new FlowException($"Check the exact remote and base branch for {t.Name}.");
            }

            if (!string.IsNullOrWhiteSpace(t.Workflow) && !SafeRelative(t.Workflow))
            {
                throw new FlowException("Workflow paths must stay inside the checkout.");
            }
        }
    }

    public static void CheckScope(Scope s)
    {
        if (s.Tenant == Guid.Empty || new[] { s.Organization, s.Project, s.Team, s.Board, s.Area, s.Iteration }
                .Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 320 || x.Any(char.IsControl)
                    || x.Split('\\').Any(segment => segment is "" or "." or "..") || x.IndexOfAny(['/', '?', '#', '\'']) >= 0))
        {
            throw new FlowException("Configure the organization, project, team, board, area, iteration and Entra tenant.");
        }
    }

    public static bool BranchName(string? name) => !string.IsNullOrWhiteSpace(name)
        && SafeRelative(name) && !name.StartsWith('-') && !name.Contains("..")
        && name.All(c => char.IsAsciiLetterOrDigit(c) || "-._/".Contains(c));

    private static bool ValidRemote(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsWhiteSpace) && value.IndexOfAny(['?', '#', '*']) < 0
        && ((Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "ssh"
            && uri.UserInfo is "" or "git" && uri.AbsolutePath.Length > 1)
            || (value.StartsWith("git@", StringComparison.Ordinal) && value.Contains(':') && !value.EndsWith(':')));

    public Task<Workspace> Join(string home, string key, Dictionary<string, string> paths, CancellationToken ct) =>
        Handle(PreviewJoin(home, key, paths) with { Setup = new(Joined: true) }, ct);

    public Workspace PreviewJoin(string home, string key, Dictionary<string, string> paths)
    {
        CheckProjectFolder(home);
        var map = projects.Shared(home, ValidKey(key));
        CheckMap(map);
        if (map.Key != key)
        {
            throw new FlowException("The selected shared config belongs to another project.");
        }

        foreach (var target in map.Targets.Where(t => t.Remote == map.HomeRemote))
        {
            paths.TryAdd(target.Name, home);
        }

        return new Workspace(map, home, paths);
    }

    public async Task<Workspace> Handle(Workspace candidate, CancellationToken ct)
    {
        var map = candidate.Map;
        CheckMap(map);
        CheckAvailable(map.Key);
        await CheckPaths(candidate, ct);
        candidate = candidate with { Setup = candidate.Setup ?? new() };
        projects.Save(candidate);
        return candidate;
    }

    public void CheckAvailable(string key)
    {
        if (projects.List().Any(p => p.Key == key))
        {
            throw new FlowException("This project is already on this computer. Open it from Local projects.");
        }
    }

    internal void CheckProjectFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new FlowException("Choose the full path of a local project checkout.");
        }

        if (appFolder is not null && Path.GetRelativePath(appFolder, path) == "." ||
            checkout.HasFile(path, "Studio Flow.exe") && checkout.HasFile(path, "StudioFlow.Web.dll") ||
            checkout.HasFile(path, "StudioFlow.slnx") && checkout.HasFile(path, "src/StudioFlow.Web/StudioFlow.Web.csproj"))
        {
            throw new FlowException("That folder runs Studio Flow. Choose your team’s Home or code repo instead.");
        }
    }

    public async Task CheckPaths(Workspace candidate, CancellationToken ct)
    {
        CheckProjectFolder(candidate.Home);
        foreach (var path in candidate.Directories.Values.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            CheckProjectFolder(path);
        }

        var map = candidate.Map;
        map.Scope.RepositoryName(map.HomeRemote);
        foreach (var target in map.Targets)
        {
            map.Scope.RepositoryName(target.Remote);
        }
        if (candidate.Directories.Keys.Any(k => !map.Targets.Any(t => t.Name == k)))
        {
            throw new FlowException("Supply paths only for the target keys in the project map.");
        }

        if (await checkout.Origin(candidate.Home, ct) != map.HomeRemote)
        {
            throw new FlowException("Home origin must match the exact configured Git remote.");
        }

        foreach (var target in map.Targets)
        {
            string path = candidate.TargetPath(target.Name);
            if (!string.IsNullOrEmpty(path) && await checkout.Origin(path, ct) != target.Remote)
            {
                throw new FlowException($"The checkout for {target.Name} has a different origin.");
            }
        }
    }
}
