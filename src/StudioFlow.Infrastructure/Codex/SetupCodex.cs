using System.Text.Json;
using Microsoft.Win32;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;
using StudioFlow.Application.Projects.RegisterProject;
using StudioFlow.Infrastructure.Processes;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Codex;

internal interface ISetupChannel : IAsyncDisposable
{
    Task<JsonElement> Connect(string folder, CancellationToken ct);
    Task<JsonElement> Call(string method, object parameters, CancellationToken ct);
}

public sealed partial class AppServer : ISetupChannel
{
    Task<JsonElement> ISetupChannel.Connect(string folder, CancellationToken ct) => Initialize(folder, false, ct);

    Task<JsonElement> ISetupChannel.Call(string method, object parameters, CancellationToken ct) =>
        method is "account/read" or "skills/list" or "thread/read" or "thread/turns/list"
            ? Request(method, parameters, ct)
            : throw new FlowException("Setup can only read Codex status.");
}

internal sealed class SetupCodex(string? folder, string data, int port, Func<string, bool> launch,
    Func<ISetupChannel>? channel = null, Func<CancellationToken, Task<bool>>? health = null) : ISetupCodex
{
    internal const string Skill = "studio-flow:bootstrap-project";
    private const string Plugin = "studio-flow@studio-flow-local";
    private const string Package = "plugins/studio-flow";
    private const string Entry = "skills/bootstrap-project/SKILL.md";
    private const string Market = ".agents/plugins/marketplace.json";
    private string Origin => $"http://127.0.0.1:{port}";

    public bool Open(SetupAction action, SetupSession? session = null) => action switch
    {
        SetupAction.Install when folder is not null && File.Exists(Path.Join(folder, Market)) =>
            launch("codex://plugins/studio-flow?marketplacePath=" + Uri.EscapeDataString(Path.GetFullPath(Path.Join(folder, Market)))),
        SetupAction.Resume when session is not null && session.Thread != Guid.Empty => launch($"codex://threads/{session.Thread:D}"),
        SetupAction.OpenCodex => launch("codex://skills"),
        _ => false
    };

    private async Task<bool> Healthy(CancellationToken ct)
    {
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 512_000 };
        using var page = await client.GetAsync(Origin + "/", ct);
        return page.StatusCode == System.Net.HttpStatusCode.OK &&
            (await page.Content.ReadAsStringAsync(ct)).Contains("Local projects · Studio Flow", StringComparison.Ordinal);
    }

    public Task<SetupState> Inspect(SetupSession? session, CancellationToken ct, Action<SetupSession>? prepare = null) =>
        Check(session, ct, prepare, null);

    private sealed class DraftCheck
    {
        public bool MatchesPreview { get; set; }
        public string? First { get; set; }
        public ChecklistReceipt? Later { get; set; }
    }

    public async Task<SetupVerification> Verify(SetupSession candidate, CancellationToken ct)
    {
        var proof = new DraftCheck();
        var state = await Check(candidate, ct, null, proof);
        if (state is SetupState.Waiting or SetupState.Pending or SetupState.Unavailable)
        {
            state = proof.MatchesPreview || proof.First is not null ? SetupState.Waiting : SetupState.WrongSession;
        }

        return new(state, proof.First, proof.Later);
    }

    private async Task<SetupState> Check(SetupSession? session, CancellationToken ct, Action<SetupSession>? prepare, DraftCheck? proof)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        try
        {
            if (folder is null || !File.Exists(Path.Join(folder, Market)))
            {
                return SetupState.CheckFolder;
            }

            if (channel is null && OperatingSystem.IsWindows() && !HasDesktop())
            {
                return SetupState.InstallCodex;
            }

            if (channel is null && CodexAppServerPath.Locate() is null)
            {
                return SetupState.InstallCli;
            }

            if (!await (health ?? Healthy)(token))
            {
                return SetupState.SiteUnavailable;
            }

            await using var client = channel?.Invoke() ?? new AppServer();
            var hello = await client.Connect(folder, token);
            var home = hello.Text("codexHome");
            if (home is null || !Path.IsPathFullyQualified(home) || hello.Text("platformFamily") !=
                (OperatingSystem.IsWindows() ? "windows" : "unix"))
            {
                return SetupState.Unavailable;
            }

            var response = await client.Call("account/read", new { refreshToken = false }, token);
            var account = response.Part("account");
            var user = response.Text("userId") ?? account.Text("email");
            if (account.Text("type") != "chatgpt" || string.IsNullOrWhiteSpace(user))
            {
                return SetupState.SignIn;
            }

            var binding = Digest.Of(folder, data, home, user, Origin);
            if (session is not null && session.Binding != binding)
            {
                return SetupState.WrongSession;
            }

            var list = await client.Call("skills/list", new { cwds = new[] { folder }, forceReload = true }, token);
            var state = Discover(home, list, out var path);
            if (state != SetupState.Ready)
            {
                return state;
            }

            if (session?.SkillPath is { } known && !SameFolder(path, known) &&
                !(session.Draft is null && SameFolder(known, LocalFiles.Under(home, "plugins/cache/studio-flow-local/studio-flow/1.0.3/" + Entry))))
            {
                return SetupState.WrongSession;
            }

            if (session?.Draft is { } draft)
            {
                if (draft.Id == Guid.Empty || !SameFolder(draft.Folder, folder) ||
                    !SameFolder(draft.Reference, Reference(draft.Id)) || draft.Digest != Digest.Of(LocalFiles.ReadText(draft.Reference)))
                {
                    return SetupState.WrongSession;
                }

                if (session.Turn is null && proof is null)
                {
                    return session.PendingThread is null ? SetupState.Draft : SetupState.Pending;
                }

                return await CheckDraft(client, session, folder, proof, token);
            }

            if (session is not null)
            {
                var read = await client.Call("thread/read", new { threadId = session.Thread, includeTurns = true }, token);
                var prior = Match(session, folder, read.Part("thread"));
                if (prior != SetupState.Unsent || prepare is null)
                {
                    return prior;
                }
            }
            if (prepare is null)
            {
                return SetupState.Ready;
            }

            // Prepare only local facts. A conversation must prove its own identity after the developer sends the text.
            var id = Guid.NewGuid();
            var reference = Reference(id);
            if (reference.Any(char.IsControl) || reference.Contains('"'))
            {
                return SetupState.CheckFolder;
            }

            LocalFiles.Write(reference, Context(folder), overwrite: false);
            var next = new SetupDraft(id, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), folder, reference,
                Digest.Of(LocalFiles.ReadText(reference)));
            prepare(new(session?.Thread ?? Guid.Empty, binding, RetryId: session?.RetryId, SkillPath: path, Draft: next));
            return SetupState.Draft;
        }
        catch (HttpRequestException)
        {
            return SetupState.SiteUnavailable;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return session is null ? SetupState.Unavailable : SetupState.Pending;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or JsonException or KeyNotFoundException
            or UnauthorizedAccessException or ArgumentException or FlowException or System.Security.SecurityException)
        {
            return session is null ? SetupState.Unavailable : SetupState.Pending;
        }
    }

    private string Reference(Guid id) => LocalFiles.Under(data, $"setup/draft-{id:N}.json");

    private JsonElement Context(string checkout)
    {
        // The desktop might not inherit the site's PATH. Only use its matching product build.
        var helper = BootstrapChat.Helper(checkout);
        var host = BootstrapChat.Host(checkout);
        return JsonSerializer.SerializeToElement(new
        {
            site = Origin,
            workspace = checkout,
            STUDIOFLOW_PORT = port,
            STUDIOFLOW_DATA = data,
            dotnet = File.Exists(host) ? host : null,
            helper = File.Exists(helper) ? helper : null
        });
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool HasDesktop()
    {
        using var handler = Registry.ClassesRoot.OpenSubKey("codex");
        return handler?.GetValue("URL Protocol") is not null;
    }

    private static bool MatchesRequest(SetupSession session, JsonElement[] input)
    {
        if (session.SkillPath is { } path)
        {
            return input is [var skill] && skill.Text("type") == "skill" && skill.Text("name") == Skill &&
                skill.Text("path") == path;
        }

        // Read old receipts without keeping the retired instructions in the launcher.
        const string previousRequest = "B2B0BC93C1A333A3B3D5955992E557332ADEC43C0F654524EB01F24DE2A96296";
        return input is [var label, ..] && label.Text("type") == "text" && label.Text("text") is { } text &&
            Digest.Of(text) == previousRequest && (input.Length == 1 ||
            input.Length == 2 && input[1].Text("type") == "skill" && input[1].Text("name") == Skill);
    }

    private static bool SameFolder(string? left, string right) => left is not null &&
        Path.TrimEndingDirectorySeparator(left).Equals(Path.TrimEndingDirectorySeparator(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // Desktop may append one line ending on send. All other characters belong to the invocation.
    private static bool SameInvocation(string? text, string invocation) =>
        text == invocation || text == invocation + "\n" || text == invocation + "\r\n";

    // Discover verifies the installed skill and guide against this build. Shell formatting is not identity.
    private static bool Replied(JsonElement turn) => turn.Text("status") == "completed" &&
        turn.Text("itemsView") is null or "full" && turn.Rows("items").Any(i =>
            i.Text("type") == "agentMessage" && !string.IsNullOrWhiteSpace(i.Text("text")));

    private static async Task<SetupState> CheckDraft(ISetupChannel client, SetupSession session, string folder,
        DraftCheck? proof, CancellationToken ct)
    {
        if (session.Thread == Guid.Empty || session.SkillPath is not { } skill || session.Draft is not { } draft)
        {
            return SetupState.WrongSession;
        }

        var read = await client.Call("thread/read", new { threadId = session.Thread, includeTurns = false }, ct);
        var thread = read.Part("thread");
        if (thread.Text("id") != session.Thread.ToString("D") || !SameFolder(thread.Text("cwd"), folder) ||
            thread.Part("ephemeral").ValueKind != JsonValueKind.False ||
            thread.Text("source") is not ("vscode" or "appServer" or "cli") ||
            thread.Part("forkedFromId").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ||
            thread.Part("parentThreadId").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ||
            session.RetryId is null && (thread.Part("createdAt").ValueKind != JsonValueKind.Number ||
                !thread.Part("createdAt").TryGetInt64(out var created) || created < draft.Created))
        {
            return SetupState.WrongSession;
        }

        if (proof is not null)
        {
            proof.MatchesPreview = SameInvocation(thread.Text("preview"), draft.Invocation);
        }

        // Always verify the first user message in this single known thread, even on resume.
        var page = await TurnPage(client, session.Thread, "asc", null, ct);
        if (page.Rows("data") is not [var first])
        {
            return SetupState.Waiting;
        }

        var items = first.Rows("items");
        if (first.Text("itemsView") is not (null or "full") || items.Length == 0 && session.Turn is null)
        {
            return SetupState.Waiting;
        }

        var original = session.Turn ?? session.PendingTurn;
        if (first.Text("id") is not { } id || string.IsNullOrWhiteSpace(id) || original is not null && original != id ||
            items.Where(i => i.Text("type") == "userMessage").ToArray() is not [var request])
        {
            return SetupState.WrongSession;
        }

        var input = request.Rows("content");
        if (input is not [var text, ..] || text.Text("type") != "text" || !SameInvocation(text.Text("text"), draft.Invocation) ||
            input.Length != 1 && !(input.Length == 2 && input[1].Text("type") == "skill" &&
                input[1].Text("name") == Skill && SameFolder(input[1].Text("path"), skill)))
        {
            return SetupState.WrongSession;
        }

        if (proof is not null)
        {
            proof.First = id;
        }

        if (first.Text("status") is not ("completed" or "failed" or "interrupted"))
        {
            return SetupState.Waiting;
        }

        if (session.Later is { } saved)
        {
            // An interrupted setup can already have a confirmed reply from a later turn.
            if (string.IsNullOrWhiteSpace(saved.Cursor) || string.IsNullOrWhiteSpace(saved.Turn) || saved.Turn == id)
            {
                return SetupState.WrongSession;
            }

            var result = await TurnPage(client, session.Thread, "asc", saved.Cursor, ct);
            return result.Rows("data") is [var turn] && turn.Text("id") == saved.Turn &&
                Replied(turn) ? SetupState.Continue : SetupState.WrongSession;
        }
        if (Replied(first))
        {
            return SetupState.Continue;
        }

        if (proof is null || string.IsNullOrEmpty(page.Text("nextCursor")))
        {
            return SetupState.Waiting;
        }

        // Recover a failed or interrupted first reply only in the validated conversation.
        string? cursor = null;
        for (var remaining = 3; remaining > 0; remaining--)
        {
            var recent = await TurnPage(client, session.Thread, "desc", cursor, ct);
            if (recent.Rows("data") is not [var turn] || turn.Text("id") is not { } later ||
                string.IsNullOrWhiteSpace(later) || later == id)
            {
                break;
            }

            if (Replied(turn) && recent.Text("backwardsCursor") is { } anchor && !string.IsNullOrWhiteSpace(anchor))
            {
                proof.Later = new(later, anchor);
                return SetupState.Continue;
            }
            cursor = recent.Text("nextCursor");
            if (string.IsNullOrWhiteSpace(cursor))
            {
                break;
            }
        }
        return SetupState.Waiting;
    }

    private static Task<JsonElement> TurnPage(ISetupChannel client, Guid threadId, string sortDirection,
        string? cursor, CancellationToken ct) => client.Call("thread/turns/list",
            new { threadId, sortDirection, cursor, limit = 1, itemsView = "full" }, ct);

    internal static SetupState Match(SetupSession session, string folder, JsonElement thread)
    {
        if (session.Thread == Guid.Empty || thread.Text("id") != session.Thread.ToString("D") ||
            !SameFolder(thread.Text("cwd"), folder))
        {
            return SetupState.WrongSession;
        }

        var turns = thread.Rows("turns");
        if (turns.Length == 0)
        {
            var status = thread.Part("status").Text("type");
            if (status is not ("idle" or "notLoaded" or "active"))
            {
                return SetupState.Pending;
            }

            return session is { RetryId: Guid id, Turn: null, Review: null } && id != Guid.Empty && status != "active"
                && thread.Part("ephemeral").ValueKind == JsonValueKind.False ? SetupState.Unsent : SetupState.Waiting;
        }
        var first = turns[0];
        if (first.ValueKind != JsonValueKind.Object)
        {
            return SetupState.Pending;
        }

        if (session.Turn is not null && first.Text("id") != session.Turn)
        {
            return SetupState.WrongSession;
        }

        if (first.Text("status") is not ("completed" or "failed" or "interrupted" or "inProgress"))
        {
            return SetupState.Pending;
        }

        if (first.Rows("items").Where(i => i.Text("type") == "userMessage").ToArray() is not [var request] ||
            !MatchesRequest(session, request.Rows("content")))
        {
            return SetupState.WrongSession;
        }

        return turns.Any(Replied) ? SetupState.Continue : SetupState.Waiting;
    }

    private SetupState Discover(string home, JsonElement response, out string? path)
    {
        path = null;
        if (folder is null || response.Rows("data") is not [var details] || !SameFolder(details.Text("cwd"), folder))
        {
            throw new FlowException("Check the Studio Flow folder.");
        }

        var rows = details.Rows("skills").Where(s => s.Text("name") == Skill).ToArray();
        if (rows.Length == 0)
        {
            return details.Rows("errors").Length == 0 ? SetupState.Install : SetupState.Unavailable;
        }

        if (rows is not [var skill] || skill.Text("pluginId") != Plugin || skill.Text("scope") != "user")
        {
            return SetupState.Unavailable;
        }

        if (skill.Part("enabled").ValueKind == JsonValueKind.False)
        {
            return SetupState.Enable;
        }

        if (skill.Part("enabled").ValueKind != JsonValueKind.True)
        {
            return SetupState.Unavailable;
        }

        var source = LocalFiles.Under(folder, Package);
        var manifest = ".codex-plugin/plugin.json";
        using var doc = JsonDocument.Parse(LocalFiles.ReadText(LocalFiles.Under(source, manifest)));
        var version = doc.RootElement.Text("version");
        if (!Version.TryParse(version, out _) || doc.RootElement.Text("name") != "studio-flow")
        {
            return SetupState.CheckFolder;
        }

        var installed = LocalFiles.Under(home, $"plugins/cache/studio-flow-local/studio-flow/{version}");
        var expected = LocalFiles.Under(installed, Entry);
        if (!SameFolder(skill.Text("path"), expected))
        {
            return SetupState.Update;
        }

        foreach (var file in new[] { manifest, Entry, "skills/bootstrap-project/references/checklist.md" })
        {
            var target = LocalFiles.Under(installed, file);
            if (!File.Exists(target) || LocalFiles.ReadText(target) != LocalFiles.ReadText(LocalFiles.Under(source, file)))
            {
                return SetupState.Update;
            }
        }
        path = expected;
        return SetupState.Ready;
    }
}
