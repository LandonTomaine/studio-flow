using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;

namespace StudioFlow.Infrastructure.Codex;

public sealed partial class AppServer
{
    internal static string PublicationCommand(Run run, string directory)
    {
        if (!DispatchPolicy.HasPublicationGrant(run) || run.Publication is not { Claimed: false, AccessDenied: false } ||
            run.Publisher is null)
        {
            throw new FlowException("The scoped publication grant is missing.");
        }

        var executable = Path.Join(directory, OperatingSystem.IsWindows() ? "StudioFlow.Runner.exe" : "StudioFlow.Runner");
        if (!File.Exists(executable) || executable.Any(char.IsControl) || executable.Contains('\''))
        {
            throw new FlowException("Check the installed Studio Flow runner path before publication.");
        }

        var prefix = OperatingSystem.IsWindows() ? "& " : "";
        return $"Replace only the final path with the committed repo-relative proof file.\n{prefix}'{executable}' --publish {run.Id:D} {run.Dispatch:D} 'docs/demo.md'";
    }

    internal static DeliveryReport? DeliveryResult(string message) => message.TrimEnd()
        .Split('\n').LastOrDefault()?.Trim() switch
    {
        "STUDIO_FLOW_RESULT ready" => DeliveryReport.Ready,
        "STUDIO_FLOW_RESULT waiting" => DeliveryReport.Waiting,
        "STUDIO_FLOW_RESULT waiting_publish" => DeliveryReport.WaitingPublish,
        "STUDIO_FLOW_RESULT waiting_review" => DeliveryReport.WaitingReview,
        "STUDIO_FLOW_RESULT waiting_checks" => DeliveryReport.WaitingChecks,
        "STUDIO_FLOW_RESULT waiting_both" => DeliveryReport.WaitingBoth,
        "STUDIO_FLOW_RESULT blocked" => DeliveryReport.Blocked,
        _ => null
    };

    public async Task<Outcome> Drive(Run run, string input, Func<AgentEvent, Task> onEvent, Func<bool> held, CancellationToken ct)
    {
        if (held())
        {
            return new("cancelled");
        }

        var thread = run.Thread ?? throw new FlowException("No saved Codex thread.");
        // A connection used to inspect or interrupt a turn can never start one.
        var confirmed = executionThread;
        executionThread = null;
        if (confirmed is null || confirmed.Id != thread || !confirmed.ReviewerConfirmed || confirmed.Busy)
        {
            throw new FlowException("Reconnect this idle Codex thread and verify its reviewer before starting a turn.");
        }

        confirmed.RequireVerifiedSandbox();
        if (run.Purpose == Purpose.Publish)
        {
            input += "\n" + PublicationCommand(run, AppContext.BaseDirectory);
        }

        var response = await Request("turn/start", CodexModels.Turn(run, input), ct);
        if (response.Part("turn").Text("id") is not { Length: > 0 } turn)
        {
            throw new FlowException("Codex did not identify the new turn. Check the original conversation before resuming.");
        }

        await onEvent(new("Turn", "Codex started the scoped turn.", turn));
        var events = new ActivityStream(thread, turn, run.Worktree, run.CodexDelivery);
        DateTimeOffset? interruptAt = null;
        string? permissionNeeded = null;
        Task<JsonElement>? reader = null;
        while (!ct.IsCancellationRequested)
        {
            if (interruptAt is null && (held() || permissionNeeded is not null))
            {
                interruptAt = DateTimeOffset.UtcNow;
                await Send(new { method = "turn/interrupt", id = ++serial, @params = new { threadId = thread, turnId = turn } }, ct);
                await onEvent(new("Control", "Requested interruption of the runner-owned turn. Awaiting Codex confirmation."));
            }
            if (interruptAt.HasValue && DateTimeOffset.UtcNow - interruptAt.Value > TimeSpan.FromSeconds(20))
            {
                return new("uncertain", "Codex did not confirm interruption. Inspect the original thread.");
            }

            reader ??= early.Count > 0 ? Task.FromResult(early.Dequeue()) : Read(ct);
            if (await Task.WhenAny(reader, Task.Delay(240, ct)) != reader)
            {
                continue;
            }

            var message = await reader;
            reader = null;
            if (message.Text("method") is not string method)
            {
                continue;
            }

            var data = message.Part("params");
            if (message.Part("id").ValueKind != JsonValueKind.Undefined)
            {
                // No permission by default. Forward only an explicit single-command
                // human decision at the selected terminal to this exact request.
                string? issue = null;
                if (interactive && permissionNeeded is null && !interruptAt.HasValue && !held()
                    && OperatorReview.Inspect(message, run, turn, out issue) is string command)
                {
                    await onEvent(new("Permission requested", "Review one native Codex command in the runner terminal. No permission has been granted."));
                    var approved = await OperatorReview.Ask(run, command, held, ct);
                    if (approved && !held())
                    {
                        await Send(new { id = message.GetProperty("id"), result = new { decision = "accept" } }, ct);
                        await onEvent(new("Permission answered", "A person approved one command at the runner terminal.", Passed: true));
                    }
                    else
                    {
                        permissionNeeded = "The native command was not approved. The runner requested a stop.";
                        await onEvent(new("Permission answered", permissionNeeded, Passed: false));
                    }
                    continue;
                }
                var operation = method switch
                {
                    "item/commandExecution/requestApproval" => "a command",
                    "item/fileChange/requestApproval" => "a file change",
                    "item/permissions/requestApproval" => "additional permissions",
                    _ => "an interactive decision"
                };
                permissionNeeded ??= $"Codex requested approval for {operation}. " +
                    (issue ?? "Review the exact request in the original conversation.") +
                    " Studio Flow requested a stop. Check the worktree and authorization before resuming.";
                await onEvent(new("Permission", $"No permission granted for {operation}."));
                continue;
            }
            if (data.Text("threadId") != thread.ToString("D"))
            {
                continue;
            }

            if (method == "turn/completed" && data.Part("turn").Text("id") == turn)
            {
                var result = data.Part("turn");
                var error = result.Part("error").Text("message");
                if (result.Text("status") is not { Length: > 0 } status)
                {
                    throw new FlowException("Codex did not report the final turn status. Check the original conversation.");
                }

                await onEvent(new("Turn status", $"Codex reported {status}."));
                return new(status, permissionNeeded ?? (error is null ? null : VisibleActivity.Clean(error)));
            }
            if (data.Text("turnId") != turn)
            {
                continue;
            }

            if (run.CodexDelivery && method == "item/completed" &&
                data.Part("item") is var report && report.Text("type") == "agentMessage" &&
                report.Text("phase") != "commentary" && report.Text("text") is { } text &&
                DeliveryResult(text) is { } statusReport)
            {
                await onEvent(new("Delivery report", statusReport.ToString(), turn));
            }

            if (NativeReview.Event(method, data) is { } review)
            {
                if (review.Passed == false)
                {
                    permissionNeeded = review.Text;
                }

                await onEvent(review);
                continue;
            }
            foreach (var item in events.Receive(method, data))
            {
                await onEvent(item);
            }
        }
        ct.ThrowIfCancellationRequested();
        return new("cancelled");
    }
}
