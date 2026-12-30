using System.Text.Json;
using System.Text.RegularExpressions;
using StudioFlow.Application.Delivery.WorkInCodex;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.FinishSetup;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Codex;

// Never launch tests or tools in a trusted hook. Native hooks can execute outside the agent sandbox.
// Listen only for the exact interactive skill input and its defined handoff in this same conversation.
public static partial class CompletionHook
{
    private sealed record Session(StoryDraft Story, string Turn, string Settings, Result? Passed = null, bool Failed = false);
    private const string Retry = "The approved fast check has no current passing result. Follow the interactive ticket check in the delivery guide. Correct only in-scope failures. If approval or access is missing, report the blocker and stop.";
    private const string Halt = "Delivery not verified. Check the approved fast tests and their result before handing off.";

    [GeneratedRegex(@"\A\$deliver-ticket Interactive mode for Studio Flow project '([a-z0-9-]{1,48})', (?:Feature #([1-9]\d{0,9})|Standalone), (?<type>User Story|Bug) #([1-9]\d{0,9}), target '([a-z0-9-]{1,48})'\.\z", RegexOptions.CultureInvariant)]
    private static partial Regex Invocation();

    private static string Location(LocalFiles files, Guid thread) => files.PathFor($"interactive/{thread:N}.json");
    private static string Settings(Workspace project) => Digest.Of(JsonSerializer.Serialize(project, LocalFiles.Json));

    private static bool Enabled(Workspace project, string name) =>
        project.Setup?.Verified(name) == true && project.Setup.Repos?.SingleOrDefault(x => x.Name == name)?.Hook == HookChoice.Installed;

    public static object Respond(string data, JsonElement input)
    {
        if (BootstrapChat.FindCheckout() is not { } app || Path.GetRelativePath(app, Environment.CurrentDirectory) != "." ||
            !Path.IsPathFullyQualified(data) || !Directory.Exists(data))
        {
            return new { };
        }

        return Respond(new LocalFiles(data), app, input);
    }

    internal static object Respond(LocalFiles files, string app, JsonElement input)
    {
        if (input.Text("cwd") is not { } cwd || !Path.IsPathFullyQualified(cwd) || Path.GetRelativePath(app, cwd) != "." ||
            !Guid.TryParseExact(input.Text("session_id"), "D", out var thread) || thread == Guid.Empty ||
            !Guid.TryParseExact(input.Text("turn_id"), "D", out var turn) || turn == Guid.Empty)
        {
            return new { };
        }

        var path = Location(files, thread);
        var store = new ProjectFiles(files);
        var previous = LocalFiles.Optional<Session>(path);
        if (input.Text("hook_event_name") == "UserPromptSubmit")
        {
            var match = Invocation().Match((input.Text("prompt") ?? "").Trim());
            if (match.Success && int.TryParse(match.Groups[3].Value, out var story))
            {
                var parent = match.Groups[2];
                if (parent.Success && !int.TryParse(parent.Value, out _))
                {
                    return new { };
                }

                var draft = new StoryDraft(match.Groups[1].Value, parent.Success ? int.Parse(parent.Value) : null,
                    story, match.Groups[4].Value)
                { Type = match.Groups["type"].Value };
                if (previous is not null && previous.Story != draft)
                {
                    return new { decision = "block", reason = "Use a new local conversation for a different ticket." };
                }

                if (previous is null && File.Exists(files.PathFor($"projects/{draft.Project}.json")))
                {
                    var project = store.Get(draft.Project);
                    if (Enabled(project, draft.Target))
                    {
                        LocalFiles.Write(path, new Session(draft, turn.ToString(), Settings(project)), overwrite: false);
                    }
                }
            }
            if (previous is not null && previous.Turn != turn.ToString())
            {
                LocalFiles.Write(path, previous with { Turn = turn.ToString(), Failed = false });
            }

            return new { };
        }

        if (previous is null || input.Text("hook_event_name") != "Stop" ||
            input.Text("last_assistant_message")?.TrimStart().StartsWith("Ready for review", StringComparison.OrdinalIgnoreCase) != true)
        {
            return new { };
        }

        try
        {
            var project = store.Get(previous.Story.Project);
            if (previous.Turn == turn.ToString() && previous.Settings == Settings(project) &&
                Enabled(project, previous.Story.Target) && previous.Passed is { Count: > 0 } result &&
                result.Current(project.TargetPath(previous.Story.Target)))
            {
                return new { };
            }
        }
        catch (Exception e) when (e is FlowException or IOException or UnauthorizedAccessException) { /* Missing proof stays blocked. */ }

        if (input.Part("stop_hook_active").ValueKind != JsonValueKind.False)
        {
            return new { @continue = false, stopReason = Halt, systemMessage = Halt };
        }

        return new { decision = "block", reason = (previous.Failed ? "The last fast check failed. " : "") + Retry };
    }
}
