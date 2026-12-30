namespace StudioFlow.Application.Projects;

public sealed record Scope(string Organization, string Project, string Team, string Board, string Area,
    string Iteration, Guid Tenant, Guid? SignOffColumnId = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireProjectTag { get; init; }
    public string Url => $"https://dev.azure.com/{Uri.EscapeDataString(Organization)}/{Uri.EscapeDataString(Project)}";
    public string TeamUrl => $"{Url}/{Uri.EscapeDataString(Team)}";
    public string WorkItem(int id) => $"{Url}/_workitems/edit/{id}";
    public string BoardUrl => $"{Url}/_boards/board/t/{Uri.EscapeDataString(Team)}/{Uri.EscapeDataString(Board)}";

    public string RepositoryName(string remote, bool httpsOnly = false)
    {
        var https = Url + "/_git/";
        var ssh = $"git@ssh.dev.azure.com:v3/{Organization}/{Project}/";
        var prefix = remote.StartsWith(https, StringComparison.OrdinalIgnoreCase) ? https :
            !httpsOnly && remote.StartsWith(ssh, StringComparison.OrdinalIgnoreCase) ? ssh : null;
        if (prefix is not null)
        {
            var name = Uri.UnescapeDataString(remote[prefix.Length..]);
            if (RegisterProject.RegisterProject.SafeRelative(name) && name.IndexOfAny(['/', '\\', '?', '#', '*']) < 0 &&
                remote.Equals(prefix + Uri.EscapeDataString(name), StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }
        throw new FlowException(httpsOnly ? "Choose Azure Repos HTTPS clones from this board's project." :
            "Use an exact Azure Repos target in the configured organization and project.");
    }
}

public sealed record Target(string Name, string Remote, string Branch, string Workflow, string Validate,
    DeliveryPlan? Delivery = null);
public sealed record ProjectMap(int Schema, string Key, string Name, string HomeRemote,
    string Trunk, Scope Scope, Target[] Targets);
public sealed record SetupTracking(int? Id);
public sealed record Workspace(ProjectMap Map, string Home, Dictionary<string, string> Directories)
{
    // Local progress never travels with the Home Repo map.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FinishSetup.ProjectProgress? Setup { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SetupTracking? Tracking { get; init; }
    public string Key => Map.Key;
    public string TargetPath(string name) => Directories.GetValueOrDefault(name) ?? "";
}

public sealed record Readiness(string[] Missing)
{
    public bool Ready => Missing.Length == 0;
    public string? MissingFile { get; init; }
    public string? SetupStep { get; init; }
    public string Message => Ready ? "Ready to queue" : string.Join(" ", Missing) +
        (MissingFile is null ? "" : $" Check {MissingFile}.");
}

public interface IProjects
{
    IReadOnlyList<Workspace> List();
    Workspace Get(string key);
    ProjectMap Shared(string path, string key);
    void Save(Workspace workspace);
    void Update(Workspace expected, Workspace workspace);
}

public interface ICheckout
{
    Task<string> Origin(string path, CancellationToken ct);
    Task<string> Branch(string path, CancellationToken ct);
    bool HasFile(string path, string relative);
    bool CanRun(string path, string command);
}

public sealed class FlowException(string message, bool denied = false) : Exception(message)
{
    public bool Denied { get; } = denied;
    public string? SetupStep { get; init; }
    public string? MissingFile { get; init; }
}
