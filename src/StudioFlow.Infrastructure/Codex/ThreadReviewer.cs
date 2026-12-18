using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;

namespace StudioFlow.Infrastructure.Codex;

public sealed partial class AppServer
{
    public async Task<ThreadInfo> SetReviewer(Run run, ThreadInfo current, CancellationToken ct)
    {
        current.RequireVerifiedSandbox();
        if (executionThread != current || terminalRun == run.Id || run.Held || current.Busy || run.ActiveTurn is not null || run.Dispatch.HasValue ||
            run.Stage != Stage.Driving || run.Review is not { Restored: false } scope || scope.Dispatch == Guid.Empty ||
            scope.Thread != run.Thread || scope.Thread != current.Id || scope.Prior != current.Reviewer ||
            scope.Prior != run.OriginalReviewer || current.Reviewer == run.Settings?.Reviewer ||
            current.Reviewer == Reviewer.Unknown || !current.ReviewerConfirmed)
        {
            throw new FlowException("No idle, verified conversation is available for this reviewer selection.");
        }

        var reviewer = run.Settings?.Reviewer switch
        {
            Reviewer.AutoReview => "auto_review",
            Reviewer.User => "user",
            _ => throw new FlowException("Choose a supported reviewer.")
        };
        // An incomplete change invalidates the prior confirmation, even after an ACK.
        executionThread = null;
        var reply = await Request("thread/settings/update", new { threadId = current.Id, approvalsReviewer = reviewer }, ct);
        if (reply.ValueKind != JsonValueKind.Object || reply.EnumerateObject().Any())
        {
            throw new FlowException("Unexpected Codex reviewer response. No turn started.");
        }

        // ACK means accepted. A matching settings notification must also report
        // the actual reviewer and unchanged controls before any turn can start.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            while (true)
            {
                var message = early.Count > 0 ? early.Dequeue() : await Read(timeout.Token);
                if (message.Part("id").ValueKind != JsonValueKind.Undefined)
                {
                    throw new FlowException("Codex requested another decision before confirming the reviewer.");
                }

                if (message.Text("method") != "thread/settings/updated")
                {
                    continue;
                }

                var verified = VerifySettings(run, current, message.Part("params"), connectedPolicy, connectedSandbox);
                interactive = verified.Reviewer == Reviewer.User && !Console.IsInputRedirected && !Console.IsOutputRedirected;
                executionThread = verified;
                return verified;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FlowException("Codex did not report the requested reviewer in time. No turn started.");
        }
    }

    internal static ThreadInfo VerifySettings(Run run, ThreadInfo prior, JsonElement data, JsonElement policy, JsonElement sandbox)
    {
        var settings = data.Part("threadSettings");
        var actual = NativeReview.Read(settings);
        var verifiedSandbox = NativeSandbox.Read(settings, run.Worktree, notification: true);
        if (data.Text("threadId") != run.Thread?.ToString("D") || run.Thread != prior.Id ||
            actual == Reviewer.Unknown || actual != run.Settings?.Reviewer ||
            verifiedSandbox == FileSandbox.Unverified || verifiedSandbox != prior.Sandbox ||
            !string.Equals(settings.Text("cwd"), run.Worktree, OperatingSystem.IsWindows() ?
                StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
            policy.ValueKind is not (JsonValueKind.String or JsonValueKind.Object) || sandbox.ValueKind != JsonValueKind.Object ||
            !JsonElement.DeepEquals(settings.Part("approvalPolicy"), policy) ||
            !JsonElement.DeepEquals(settings.Part("sandboxPolicy"), sandbox) ||
            settings.Text("model") != prior.Model || settings.Text("effort") != prior.Effort ||
            settings.Part("effort").ValueKind is not (JsonValueKind.Null or JsonValueKind.String or JsonValueKind.Undefined))
        {
            throw new FlowException("Codex did not verify the same thread, model, reasoning level, permissions and requested reviewer. No turn started.");
        }

        return prior with { ReviewerConfirmed = true, Reviewer = actual, NativeControls = NativeReview.Describe(settings) };
    }
}
