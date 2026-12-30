using System.Text.Json;
using StudioFlow.Application.Delivery;

namespace StudioFlow.Infrastructure.Codex;

// Parse the native policy on this connection only. A display label, profile name,
// command reviewer or a previously saved confirmation cannot establish confinement.
internal static class NativeSandbox
{
    internal static FileSandbox Read(JsonElement settings, string worktree, bool notification = false)
    {
        if (!UniqueObject(settings))
        {
            return FileSandbox.Unverified;
        }

        var property = notification ? "sandboxPolicy" : "sandbox";
        var sandbox = settings.Part(property);
        if (!UniqueObject(sandbox) || HasConflictingPolicy(settings, notification) ||
            !SameDirectory(settings.Text("cwd"), worktree) || !KnownApproval(settings.Part("approvalPolicy")))
        {
            return FileSandbox.Unverified;
        }

        var mode = sandbox.Text("type") switch
        {
            "dangerFullAccess" => FileSandbox.FullAccess,
            "readOnly" => FileSandbox.ReadOnly,
            "workspaceWrite" => FileSandbox.WorkspaceWrite,
            _ => FileSandbox.Unverified
        };
        if (mode == FileSandbox.Unverified)
        {
            return mode;
        }

        if (mode == FileSandbox.FullAccess)
        {
            return sandbox.GetPropertyCount() == 1 ? mode : FileSandbox.Unverified;
        }

        if (!CompatibleProfile(settings.Part("activePermissionProfile"), mode))
        {
            return FileSandbox.Unverified;
        }

        foreach (var field in sandbox.EnumerateObject())
        {
            var valid = field.Name switch
            {
                "type" => true,
                "networkAccess" => BooleanValue(field.Value),
                "excludeSlashTmp" or "excludeTmpdirEnvVar" => mode == FileSandbox.WorkspaceWrite && BooleanValue(field.Value),
                "writableRoots" => mode == FileSandbox.WorkspaceWrite && field.Value.ValueKind == JsonValueKind.Array &&
                    field.Value.EnumerateArray().All(root => root.ValueKind == JsonValueKind.String &&
                        SameDirectory(root.GetString(), worktree)),
                _ => false
            };
            if (!valid)
            {
                return FileSandbox.Unverified;
            }
        }
        return mode;
    }

    private static bool HasConflictingPolicy(JsonElement settings, bool notification)
    {
        var other = notification ? "sandbox" : "sandboxPolicy";
        return settings.EnumerateObject().Any(field => field.Name.Equals(other, StringComparison.OrdinalIgnoreCase) ||
            field.Name.Equals("activePermissionProfile", StringComparison.OrdinalIgnoreCase) && field.Name != "activePermissionProfile");
    }

    private static bool SameDirectory(string? path, string worktree) =>
        path is not null && Path.IsPathFullyQualified(path) &&
        string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(worktree),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool UniqueObject(JsonElement value) => value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == value.GetPropertyCount();

    private static bool BooleanValue(JsonElement value) => value.ValueKind is JsonValueKind.True or JsonValueKind.False;

    private static bool CompatibleProfile(JsonElement profile, FileSandbox mode) =>
        profile.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ||
        UniqueObject(profile) && profile.EnumerateObject().All(field => field.Name is "id" or "extends") &&
        profile.Part("extends").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null &&
        profile.Text("id") == (mode == FileSandbox.ReadOnly ? ":read-only" : ":workspace");

    private static bool KnownApproval(JsonElement policy)
    {
        if (policy.ValueKind == JsonValueKind.String)
        {
            return policy.GetString() is "untrusted" or "on-request" or "never";
        }

        if (!UniqueObject(policy) || policy.GetPropertyCount() != 1)
        {
            return false;
        }

        var flags = policy.Part("granular");
        return UniqueObject(flags) && flags.TryGetProperty("mcp_elicitations", out _) &&
            flags.TryGetProperty("rules", out _) && flags.TryGetProperty("sandbox_approval", out _) &&
            flags.EnumerateObject().All(flag => BooleanValue(flag.Value) &&
                flag.Name is "mcp_elicitations" or "rules" or "sandbox_approval" or "request_permissions" or "skill_approval");
    }
}
