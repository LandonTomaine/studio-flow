using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;

namespace StudioFlow.Infrastructure.Codex;

// Only presentation-safe fields from the native server. Do not retain a request,
// proposed policy, tokens, command arguments or reviewer rationale.
internal static class NativeReview
{
    // Connect without overrides except when starting a legacy one-shot
    // attempt or restoring the original reviewer on the recorded thread.
    internal static Dictionary<string, object> Arguments(Run run, Reviewer? requested)
    {
        var args = new Dictionary<string, object> { ["cwd"] = run.Worktree };
        if (run.Thread is Guid existing)
        {
            args["threadId"] = existing.ToString("D");
        }
        else
        {
            args["ephemeral"] = false;
        }

        if (requested is null)
        {
            return args;
        }

        if (run.Review is not { Restored: false } scope || scope.Prior == Reviewer.Unknown ||
            run.OriginalReviewer != scope.Prior || scope.Thread == Guid.Empty || scope.Thread != run.Thread ||
            scope.Dispatch == Guid.Empty)
        {
            throw new FlowException("No verified reviewer scope exists for this conversation.");
        }

        args["approvalsReviewer"] = requested switch
        {
            Reviewer.AutoReview when scope.Prior == Reviewer.AutoReview && run.Settings?.Reviewer == Reviewer.User
                && run.ActiveTurn is null && run.Dispatch is null => "auto_review",
            Reviewer.AutoReview when scope.Prior == Reviewer.User && run.Settings?.Reviewer is null
                && !run.Held && run.Stage == Stage.Driving && run.Dispatch is null
                && run.ActiveTurn is null && run.Purpose != Purpose.Feedback && run.Pending.Length == 0 && run.Pr is null
                => "auto_review",
            Reviewer.User when scope.Prior == Reviewer.User && run.ActiveTurn is null && run.Dispatch is null => "user",
            _ => throw new FlowException("The reviewer request is outside the original delivery attempt.")
        };
        return args;
    }

    internal static Reviewer Read(JsonElement response) => response.Text("approvalsReviewer") switch
    {
        "user" => Reviewer.User,
        "auto_review" or "guardian_subagent" => Reviewer.AutoReview,
        _ => Reviewer.Unknown
    };

    internal static bool Confirmed(Run run, Reviewer? requested, JsonElement response)
    {
        var actual = Read(response);
        if (actual == Reviewer.Unknown)
        {
            return false;
        }

        if (requested.HasValue)
        {
            return requested == actual;
        }

        return run.ExpectedReviewer == actual || (run.Thread is null && run.ExpectedReviewer == Reviewer.Unknown);
    }

    internal static string Describe(JsonElement response)
    {
        var reviewer = response.Text("approvalsReviewer") switch
        {
            "user" => "User",
            "auto_review" or "guardian_subagent" => "Codex Auto-review",
            _ => "Reviewer unreported"
        };
        var approval = response.Text("approvalPolicy") switch
        {
            "on-request" => "on request",
            "on-failure" => "on failure",
            "untrusted" => "untrusted commands",
            "never" => "never prompt",
            _ => "custom policy"
        };
        var sandbox = response.Part("sandbox");
        if (sandbox.ValueKind == JsonValueKind.Undefined)
        {
            sandbox = response.Part("sandboxPolicy");
        }

        var mode = sandbox.Text("type") switch
        {
            "readOnly" => "read-only",
            "workspaceWrite" => "workspace write",
            "externalSandbox" => "external sandbox",
            "dangerFullAccess" => "full access",
            _ => "sandbox unreported"
        };
        var network = sandbox.Part("networkAccess").ValueKind switch
        {
            JsonValueKind.False => "network off",
            JsonValueKind.True => "network on",
            _ => "network policy unreported"
        };
        return $"{reviewer} · {approval} · {mode} · {network}";
    }

    internal static AgentEvent? Event(string method, JsonElement data)
    {
        if (method == "item/autoApprovalReview/started")
        {
            return new("Native review", "Codex is reviewing this operation.");
        }

        if (method != "item/autoApprovalReview/completed")
        {
            return null;
        }

        return data.Part("review").Text("status") switch
        {
            "approved" => new("Native review", "Codex Auto-review approved the operation.", Passed: true),
            "denied" => new("Native review", "Codex Auto-review denied the operation. Check the original thread.", Passed: false),
            "timedOut" => new("Native review", "Codex Auto-review timed out. Check the original thread.", Passed: false),
            _ => new("Native review", "Codex did not confirm approval. Check the original thread.", Passed: false)
        };
    }
}
