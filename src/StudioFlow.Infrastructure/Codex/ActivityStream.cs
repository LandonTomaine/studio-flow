using System.Text.Json;
using StudioFlow.Application.Delivery;

namespace StudioFlow.Infrastructure.Codex;

public sealed class ActivityStream(Guid thread, string turn, string worktree, bool deliveryUpdates = false)
{
    private readonly Dictionary<string, string> partial = [];
    private readonly HashSet<string> withheld = [];
    private readonly HashSet<string> streamed = [];
    private readonly Dictionary<string, TestSummary> counts = [];
    private readonly HashSet<string> milestones = [];
    private string? currentPlan;

    public IEnumerable<AgentEvent> Receive(string method, JsonElement data)
    {
        if (data.Text("threadId") != thread.ToString("D") || data.Text("turnId") != turn)
        {
            yield break;
        }

        if (method == "turn/plan/updated")
        {
            // Show just the active public step. Omit the explanation, remaining
            // plan, chat messages and private reasoning.
            if (data.Part("plan").ValueKind != JsonValueKind.Array)
            {
                yield break;
            }

            var steps = data.Rows("plan");
            var index = Array.FindIndex(steps, s => s.Text("status") == "inProgress");
            if (index < 0 || steps[index].Text("step") is not { Length: > 0 } title)
            {
                yield break;
            }

            var text = VisibleActivity.Clean(title);
            var summary = $"Step {index + 1} of {steps.Length} · " + (text.Length <= 240 ? text : text[..240] + "…");
            if (currentPlan != summary)
            {
                currentPlan = summary;
                yield return new("Plan", summary);
            }
            yield break;
        }
        var item = data.Part("item");
        var id = data.Text("itemId") ?? item.Text("id") ?? "?";
        if (method is "item/commandExecution/outputDelta" or "item/reasoning/summaryTextDelta")
        {
            if (withheld.Contains(id))
            {
                yield break;
            }

            var value = partial.GetValueOrDefault(id, "") + data.Text("delta");
            bool summary = method.EndsWith("summaryTextDelta", StringComparison.Ordinal);
            if (VisibleActivity.Private(value) || value.Length > 8000)
            {
                withheld.Add(id);
                partial.Remove(id);
                yield return new(summary ? "Summary" : "Output", "[Sensitive or oversized output withheld]", Item: summary ? null : id);
                yield break;
            }
            var last = value.LastIndexOf('\n');
            if (last >= 0)
            {
                if (!summary && counts.TryGetValue(id, out var counter))
                {
                    counter.Observe(value.AsSpan(0, last));
                }

                var line = VisibleActivity.Clean(value[..last]);
                if (line.Length > 0)
                {
                    streamed.Add(id);
                    yield return new(summary ? "Summary" : "Output", line, Item: summary ? null : id);
                }
            }
            partial[id] = value[(last + 1)..];
            yield break;
        }
        if (method == "error")
        {
            yield return new("Error", VisibleActivity.Clean(data.Part("error").Text("message") ?? "Codex returned an error."));
            yield break;
        }
        if (method is not ("item/started" or "item/completed"))
        {
            yield break;
        }

        bool done = method == "item/completed";
        switch (item.Text("type"))
        {
            case "commandExecution":
                var command = item.Text("command") ?? "";
                var cwd = item.Text("cwd");
                var same = Path.IsPathFullyQualified(cwd ?? "") && cwd is not null && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(cwd)),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(worktree)),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
                var sensitiveCommand = VisibleActivity.Private(command);
                if (sensitiveCommand)
                {
                    withheld.Add(id);
                }
                // Output may be withheld independently. Preserve the exit status
                // for a safe validation command while keeping withheld text private.
                var validation = same && !sensitiveCommand && id != "?" ? command : null;
                if (!done)
                {
                    if (validation is not null)
                    {
                        counts[id] = new();
                    }

                    string? action = null;
                    if (sensitiveCommand && item.Part("commandActions").ValueKind == JsonValueKind.Array)
                    {
                        var actions = item.Rows("commandActions").Select(a => a.Text("type")).Distinct().Take(2).ToArray();
                        if (actions.Length == 1)
                        {
                            action = actions[0];
                        }
                    }
                    yield return new("Command", VisibleActivity.CommandLabel(command, action), Command: validation, Item: id);
                    yield break;
                }
                var output = partial.Remove(id, out var tail) ? tail :
                    streamed.Contains(id) ? "" : item.Text("aggregatedOutput") ?? "";
                if (!withheld.Contains(id) && !string.IsNullOrWhiteSpace(output))
                {
                    yield return new("Output", VisibleActivity.Clean(output), Item: id);
                }

                counts.Remove(id, out var tests);
                if (tail is not null && !withheld.Contains(id))
                {
                    tests?.Observe(tail);
                }

                var exit = item.Number("exitCode");
                var status = item.Text("status");
                bool passed = exit == 0 && status == "completed";
                yield return new("Command status", $"{status ?? "finished"} · exit {exit?.ToString() ?? "unknown"}",
                    Command: validation, Passed: passed, Item: id,
                    Tests: passed && validation is not null ? tests?.Result(item.Text("aggregatedOutput")) : null);
                break;
            case "agentMessage" when done && deliveryUpdates && item.Text("phase") == "commentary":
                // Only completed public updates from the current runner turn.
                var update = item.Text("text")?.Trim() switch
                {
                    "STUDIO_FLOW_UPDATE inspecting" => "Checking the story and existing work.",
                    "STUDIO_FLOW_UPDATE implementing" => "Implementing the story.",
                    "STUDIO_FLOW_UPDATE validating" => "Running checks and preparing the demo.",
                    "STUDIO_FLOW_UPDATE proof_ready" => "PR and demo ready.",
                    _ => null
                };
                if (update is not null)
                {
                    if (milestones.Add(update))
                    {
                        yield return new("Progress", update);
                    }
                }
                else if (item.Text("text") is { Length: > 0 and <= 16_000 } message &&
                    !message.StartsWith("STUDIO_FLOW_", StringComparison.Ordinal) &&
                    VisibleActivity.Clean(message) is { Length: > 0 } visible && milestones.Add(visible))
                {
                    yield return new("Agent update", visible);
                }

                break;
            case "reasoning" when done:
                // Only the public summary is eligible. Never read the content or raw reasoning.
                if (!withheld.Contains(id))
                {
                    string summary = partial.Remove(id, out var text) ? text :
                        item.Part("summary").ValueKind == JsonValueKind.Array && !streamed.Contains(id)
                            ? string.Join(" ", item.Rows("summary").Select(s => s.ValueKind == JsonValueKind.String
                                ? s.GetString() : s.Text("type") == "summary_text" ? s.Text("text") : null).Where(s => s is not null))
                            : "";
                    if (!string.IsNullOrWhiteSpace(summary))
                    {
                        yield return new("Summary", VisibleActivity.Clean(summary));
                    }
                }
                break;
            case "fileChange":
                yield return new("Files", done ? $"File update {item.Text("status")}." : "Editing the assigned checkout.");
                break;
            case "mcpToolCall":
            case "dynamicToolCall":
                yield return new("Tool", done ? $"Tool call {item.Text("status")}." : "Calling a local integration.");
                break;
        }
    }
}
