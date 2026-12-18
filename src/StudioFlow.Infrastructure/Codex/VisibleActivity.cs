using System.Text.RegularExpressions;

namespace StudioFlow.Infrastructure.Codex;

// Never persist raw JSON-RPC envelopes, hidden reasoning, chat history, environment dumps or tool arguments.
public static partial class VisibleActivity
{
    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex Escape();
    [GeneratedRegex(@"(?i)(?:access.?token|refresh.?token|authorization|extraheader|cookie|credential|client.?secret|password|api.?key|private key|bearer\s|(?:token|pat|passwd|secret|signature|session.?id)[""']?\s*[:=]|(?:--|/)(?:token|pat|password|secret|key)\s|(?:\$env:|process\.env\.|getenv\()[\w_-]*(?:key|pat|secret|token|pass)|basic\s+[a-z0-9+/]{10}|[?&](?:sig|token|key)=|https?://[^/:\s]+:[^@/\s]+@|sk-[a-z0-9-]{10,}|gh[pousr]_[\w-]+|az\s+account\s+get-access-token|(?:^|\s)(?:printenv|set-item\s+env:|get-childitem\s+env:))")]
    private static partial Regex Sensitive();
    [GeneratedRegex(@"(?i)(?<![\w-])(?:[A-Za-z0-9_-]{32,}\.[A-Za-z0-9_.-]+|[A-Za-z0-9+_/-]{48,}={0,2})(?!\w)")]
    private static partial Regex Opaque();
    public static bool Private(string value) => Sensitive().IsMatch(Escape().Replace(value, ""));

    public const string WithheldCommandDetails = " · sensitive arguments and output withheld";

    public static string CommandLabel(string command, string? action = null)
    {
        if (!Private(command))
        {
            return Clean(command);
        }
        // Fixed category labels only. Do not echo command fragments or action metadata.
        bool Has(string text) => command.Contains(text, StringComparison.OrdinalIgnoreCase);
        var label = action switch
        {
            "read" => "Read files",
            "listFiles" => "List files",
            "search" => "Search files",
            _ when Has("/pullrequests") => "Azure Repos PR request",
            _ when Has("/_apis/") || Has("az rest ") => "Azure DevOps request",
            _ when Has("git ") => "Git command",
            _ when Has("dotnet test") || Has("npm test") || Has("node --test") => "Run tests",
            _ when Has("dotnet build") || Has("npm run build") => "Build project",
            _ when Has("playwright") => "Browser check",
            _ when Has("get-content") || Has("select-string") => "Inspect files",
            _ when Has("az account") => "Azure CLI account command",
            _ when Has("powershell") || Has("pwsh") || Has("$env:") => "PowerShell command",
            _ => "Shell command"
        };
        return label + WithheldCommandDetails;
    }
    public static string Clean(string value)
    {
        var normal = Escape().Replace(value, "");
        if (Private(normal))
        {
            return "[Sensitive activity withheld]";
        }

        var safe = Opaque().Replace(normal, "[redacted]");
        return new string(safe.Where(c => !char.IsControl(c) || c is '\n' or '\t').Take(1800).ToArray()).Trim();
    }
}
