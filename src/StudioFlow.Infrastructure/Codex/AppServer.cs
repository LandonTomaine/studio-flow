using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Processes;

namespace StudioFlow.Infrastructure.Codex;

public sealed class AppServerFactory(Guid? terminalRun = null) : IConversations
{
    public IConversation Create(Reviewer? requested = null) => new AppServer(requested, terminalRun);
}

// One stdio client, one known thread, one owned turn. No changes to the
// sandbox, approval policy or global settings. No envelope or stderr logging.
public sealed partial class AppServer(Reviewer? requested = null, Guid? terminalRun = null) : IConversation
{
    private readonly Process server = new();
    private readonly Queue<JsonElement> early = new();
    private int serial;
    private bool started;
    private bool interactive;

    private JsonElement connectedPolicy;
    private JsonElement connectedSandbox;
    private ThreadInfo? executionThread;

    internal async Task<JsonElement> Initialize(string directory, bool threadSettings, CancellationToken ct)
    {
        var exe = CodexAppServerPath.Locate();
        if (exe is null)
        {
            throw new FlowException("Install Codex and sign in. App Server is unavailable.");
        }

        var start = server.StartInfo;
        start.FileName = exe;
        start.WorkingDirectory = directory;
        // Select native MXC for this process only when the operator opts in.
        // Codex enforces managed requirements and fails closed on unsupported hosts.
        if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("STUDIOFLOW_WINDOWS_MXC") == "1")
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("windows.sandbox=mxc");
        }
        start.ArgumentList.Add("app-server");
        start.ArgumentList.Add("--stdio");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardInputEncoding = start.StandardOutputEncoding = new UTF8Encoding(false);
        try
        {
            started = server.Start();
        }
        catch (Win32Exception)
        {
            throw new FlowException("Could not launch Codex App Server.");
        }
        _ = server.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var welcome = await Request("initialize", new
        {
            clientInfo = new { name = "studio_flow", title = "Studio Flow", version = "1.0.0" },
            capabilities = new { experimentalApi = threadSettings }
        }, ct);
        await Send(new { method = "initialized" }, ct);
        return welcome;
    }

    public async Task<ThreadInfo> Connect(Run run, CancellationToken ct, Func<bool>? beginThread = null, bool execution = false)
    {
        await Initialize(run.Worktree, execution && run.Settings?.Reviewer is not null, ct);
        if (execution && run.Settings is { } choice && (choice.Model is not null || choice.Reviewer is not null))
        {
            ModelChoice.Verify(choice, await Catalog(ct));
        }

        var args = CodexModels.Connection(run, requested, execution);
        ThreadInfo info;
        if (run.Thread is not Guid known)
        {
            if (beginThread?.Invoke() != true)
            {
                throw new FlowException("No fresh conversation was authorized. Check the run and manual hold.");
            }

            var created = await Request("thread/start", args, ct);
            info = DescribeConnection(created, run);
        }
        else
        {
            var resumed = await Request("thread/resume", args, ct);
            info = DescribeConnection(resumed, run);
            if (info.Id != known)
            {
                throw new FlowException("Codex returned a different conversation. No new work was started.");
            }
        }
        executionThread = execution ? info : null;
        return info;
    }

    internal ThreadInfo DescribeConnection(JsonElement response, Run run)
    {
        connectedSandbox = response.Part("sandbox");
        connectedPolicy = response.Part("approvalPolicy");
        interactive = !run.Held && requested is null && response.Text("approvalsReviewer") == "user" &&
            (terminalRun == run.Id || (run.Settings?.Reviewer == Reviewer.User && !Console.IsInputRedirected && !Console.IsOutputRedirected));
        return Describe(response.GetProperty("thread"), run) with
        {
            Sandbox = NativeSandbox.Read(response, run.Worktree),
            NativeControls = NativeReview.Describe(response),
            Reviewer = NativeReview.Read(response),
            Model = response.Text("model"),
            Effort = response.Part("reasoningEffort").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                ? null : response.Text("reasoningEffort") ?? "",
            ReviewerConfirmed = NativeReview.Confirmed(run, requested, response)
                && (terminalRun != run.Id || run.Held || interactive)
        };
    }

    internal static ThreadInfo Describe(JsonElement thread, Run run)
    {
        if (!Guid.TryParse(thread.Text("id"), out var id) || id == Guid.Empty)
        {
            throw new FlowException("No stable conversation ID returned. Check Codex.");
        }

        var cwd = thread.Text("cwd");
        if (cwd is null || !Path.IsPathFullyQualified(cwd))
        {
            throw new FlowException("Codex did not confirm the conversation checkout. Check the original thread.");
        }

        if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(cwd)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(run.Worktree)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new FlowException("Codex reopened a different checkout. Check the original conversation.");
        }

        var last = thread.Part("turns").ValueKind == JsonValueKind.Array ? thread.Rows("turns").LastOrDefault() : default;
        var status = last.Text("status");
        var busy = status == "inProgress" || thread.Part("status").Text("type") == "active";
        // A crash between FinishTurn and reviewer restoration leaves only the
        // saved scope and last turn. Require its original dispatch marker too.
        var dispatch = run.Dispatch;
        if (dispatch is null && run is { Stage: Stage.Driving, ActiveTurn: null, Review: { Restored: false } scope }
            && run.LastTurn is not null && last.Text("id") == run.LastTurn)
        {
            dispatch = scope.Dispatch;
        }

        var marker = $"Studio Flow run {run.Id:D} · dispatch {dispatch:D}";
        bool ours = last.Text("id") is string tid && tid == run.ActiveTurn;
        if (!ours && dispatch.HasValue && last.Part("items").ValueKind == JsonValueKind.Array)
        {
            ours = last.Rows("items").Where(item => item.Text("type") == "userMessage" && item.Part("content").ValueKind == JsonValueKind.Array)
                .SelectMany(u => u.Rows("content")).Any(i => i.Text("text")?.StartsWith(marker, StringComparison.Ordinal) == true);
        }

        return new(id, last.Text("id"), status, ours, busy);
    }

    private async Task Send(object value, CancellationToken ct)
    {
        var line = JsonSerializer.Serialize(value);
        await server.StandardInput.WriteLineAsync(line.AsMemory(), ct);
        await server.StandardInput.FlushAsync(ct);
    }

    private async Task<JsonElement> Read(CancellationToken ct)
    {
        var line = await server.StandardOutput.ReadLineAsync(ct);
        if (line is null)
        {
            throw new FlowException("Codex App Server disconnected. Check the original thread before resuming.");
        }

        using var json = JsonDocument.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false });
        return json.RootElement.Clone();
    }

    private async Task<JsonElement> Request(string method, object parameters, CancellationToken ct)
    {
        int id = ++serial;
        await Send(new { method, id, @params = parameters }, ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            while (true)
            {
                var message = await Read(timeout.Token);
                if (message.Text("method") is not null)
                {
                    if (message.Part("id").ValueKind != JsonValueKind.Undefined)
                    {
                        throw new FlowException("Codex requires an interactive decision. Open the original conversation.");
                    }

                    if (method is "turn/start" or "turn/interrupt" ||
                        method == "thread/settings/update" && message.Text("method") == "thread/settings/updated")
                    {
                        early.Enqueue(message);
                    }

                    continue;
                }
                if (message.Number("id") != id)
                {
                    continue;
                }

                if (message.Part("error").ValueKind == JsonValueKind.Object)
                {
                    var error = VisibleActivity.Clean(message.Part("error").Text("message") ?? "Request failed.");
                    throw new FlowException($"Codex {method} failed. {error}");
                }
                return message.GetProperty("result");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FlowException($"Codex {method} timed out. Reconcile the original session before retrying.");
        }
    }

    public async Task<bool> Interrupt(Guid thread, string turn, CancellationToken ct)
    {
        await Request("turn/interrupt", new { threadId = thread, turnId = turn }, ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            while (true)
            {
                var message = early.Count > 0 ? early.Dequeue() : await Read(timeout.Token);
                var data = message.Part("params");
                if (message.Text("method") == "turn/completed" && data.Text("threadId") == thread.ToString("D")
                    && data.Part("turn").Text("id") == turn)
                {
                    return data.Part("turn").Text("status") is "interrupted" or "completed" or "failed";
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (started && !server.HasExited)
        {
            server.StandardInput.Close();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try
            {
                await server.WaitForExitAsync(deadline.Token);
            }
            catch (OperationCanceledException) { /* Never terminate another client's conversation. */ }
        }
        server.Dispose();
    }
}
