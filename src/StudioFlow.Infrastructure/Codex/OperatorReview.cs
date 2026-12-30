using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;

namespace StudioFlow.Infrastructure.Codex;

// A person at the attached terminal can review exactly one native command.
// No response file, approval cache, browser endpoint or policy amendment.
internal static partial class OperatorReview
{
    // A narrow guard for direct commands surfaced for human review. Scripts,
    // aliases and commands that need no terminal decision can bypass this view.
    [GeneratedRegex(@"(?:--publish\b|\b(?:git(?:\.exe)?[""']?\s+(?:-[^|;&\r\n]*?\s+)?push|az(?:\.cmd|\.exe)?[""']?\s+repos\s+pr\s+(?:create|update))\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PublicationCommand();

    internal static string? Inspect(JsonElement envelope, Run run, string turn) => Inspect(envelope, run, turn, out _);

    internal static string? Inspect(JsonElement envelope, Run run, string turn, out string? issue)
    {
        issue = "Only a command tied to the active turn can be shown at this terminal.";
        if (envelope.Text("method") != "item/commandExecution/requestApproval" || run.Held ||
            envelope.Part("id").ValueKind is not (JsonValueKind.String or JsonValueKind.Number) ||
            run.Thread is not Guid thread)
        {
            return null;
        }

        var data = envelope.Part("params");
        if (data.Text("threadId") != thread.ToString("D") || data.Text("turnId") != turn ||
            string.IsNullOrWhiteSpace(data.Text("itemId")))
        {
            return null;
        }

        issue = "The request is outside the assigned local environment or working directory.";
        // Codex reserves the literal environment ID "local" for this host.
        // Older local clients omit the ID. Do not accept a remote environment.
        var environment = data.Part("environmentId");
        if (environment.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) &&
            data.Text("environmentId") != "local")
        {
            return null;
        }

        if (!string.Equals(data.Text("cwd"), run.Worktree, OperatingSystem.IsWindows() ?
            StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return null;
        }

        issue = "This request needs a different native decision. The terminal can present only a one-time command.";
        if (data.Part("kind").ValueKind != JsonValueKind.Undefined && data.Text("kind") != "command")
        {
            return null;
        }

        foreach (var field in new[] { "networkApprovalContext", "permissions", "additionalPermissions" })
        {
            if (data.Part(field).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                return null;
            }
        }

        var choices = data.Part("availableDecisions");
        if (choices.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) &&
            (choices.ValueKind != JsonValueKind.Array || !choices.EnumerateArray().Any(v =>
                v.ValueKind == JsonValueKind.String && v.GetString() == "accept")))
        {
            return null;
        }

        issue = "The complete command cannot be shown safely. Check it in the original conversation.";
        var command = data.Text("command");
        if (string.IsNullOrWhiteSpace(command) || command.Length > 1800 ||
            VisibleActivity.Clean(command) != command || command.Any(c => char.GetUnicodeCategory(c) ==
                System.Globalization.UnicodeCategory.Format))
        {
            return null;
        }

        if (!run.CodexDelivery && run.Policy is not null && PublicationCommand().IsMatch(command) && !DispatchPolicy.HasPublicationGrant(run))
        {
            issue = "Publication requires a separate runner dispatch for the tested revision. Check the local validation receipt.";
            return null;
        }
        if (run.Publisher is not null && PublicationCommand().IsMatch(command) && !command.Contains("--publish", StringComparison.Ordinal))
        {
            issue = "Use the Studio Flow publication command for the verified project account.";
            return null;
        }
        issue = null;
        return command;
    }

    internal static bool Matches(string input, string nonce) =>
        nonce.Length == 12 && string.Equals(input, "allow " + nonce, StringComparison.Ordinal);

    public static async Task<bool> Ask(Run run, string command, Func<bool> held, CancellationToken ct)
    {
        if (held() || Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            return false;
        }

        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
        var started = Stopwatch.GetTimestamp();
        var input = new StringBuilder();
        Console.WriteLine($"Codex requests one command outside the current sandbox for story #{run.Story} · {run.Id:D}");
        Console.WriteLine($"Directory {JsonSerializer.Serialize(run.Worktree)}");
        Console.WriteLine("Untrusted command, displayed as a JSON string");
        Console.WriteLine(JsonSerializer.Serialize(command));
        Console.WriteLine($"To approve only this command type allow {nonce} and press Enter. Any other answer stops this turn.");
        while (!held() && Stopwatch.GetElapsedTime(started) < TimeSpan.FromMinutes(30))
        {
            ct.ThrowIfCancellationRequested();
            while (Console.KeyAvailable)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                {
                    return !held() && !ct.IsCancellationRequested && Matches(input.ToString(), nonce);
                }

                if (key.Key == ConsoleKey.Escape || input.Length >= 64)
                {
                    return false;
                }

                if (key.Key == ConsoleKey.Backspace)
                {
                    if (input.Length > 0)
                    {
                        input.Length--;
                    }
                }
                else
                {
                    input.Append(key.KeyChar);
                }
            }
            await Task.Delay(180, ct);
        }
        return false;
    }
}
