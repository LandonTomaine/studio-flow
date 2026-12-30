using System.Text.Json;
using StudioFlow.Infrastructure.Codex;

namespace StudioFlow.Tests.Fixtures;

// Only replace the stdio peer and the desktop link. Exercise the production discovery and readback checks.
internal sealed class SetupChannel(string root) : ISetupChannel
{
    public readonly string Folder = BootstrapChat.FindCheckout() ?? throw new InvalidOperationException();
    public Guid Thread { get; private set; } = Guid.NewGuid();
    public readonly List<(string Method, JsonElement Parameters)> Calls = [];
    public readonly List<string> Links = [];
    public string User = "test-account";
    public string? OtherFolder { get; set; }
    public string? OtherSkill { get; set; }
    public bool Enabled = true;
    public bool Installed = true;
    public bool SignedIn = true;
    public bool Desktop = true;
    public bool Empty = true;
    public bool Busy { get; set; }
    public bool Lag { get; set; }
    public bool Missing { get; set; }
    public bool ItemsMissing { get; set; }
    public string? Preview { get; set; }
    public bool Forked { get; set; }
    public bool Ephemeral { get; set; }
    public bool Old { get; set; }
    public object Source { get; set; } = "appServer";
    public string? ChatCwd { get; set; }
    public string? Command { get; set; }
    public string Turn = "first";
    public string FirstStatus { get; set; } = "completed";
    public List<object> Later { get; } = [];
    public string Guide => Path.Join(Path.GetDirectoryName(Skill)!, "references", "checklist.md");
    public string Read => OperatingSystem.IsWindows()
        ? $"Get-Content -Raw -Encoding UTF8 -LiteralPath '{Guide.Replace("'", "''")}'"
        : "cat '" + Guide.Replace("'", "'\\''") + "'";
    public bool WrongScope { get; set; }
    public bool CompleteTurn = true;
    public string? GuideOutput { get; set; }
    public bool Connected = true;
    public bool ThreadUnavailable { get; set; }
    public bool Healthy = true;
    public object[]? History { get; set; }
    public string Reply = "Fixture reply";
    public string Home => Path.Join(root, "test-codex");
    public string Skill => Entry(Version);
    public string Entry(string version) => Path.Join(Home, "plugins", "cache", "studio-flow-local", "studio-flow",
        version, "skills", "bootstrap-project", "SKILL.md");
    public string Version => JsonDocument.Parse(File.ReadAllText(Path.Join(Folder, "plugins", "studio-flow",
        ".codex-plugin", "plugin.json"))).RootElement.GetProperty("version").GetString()!;

    public void Prepare()
    {
        var source = Path.Join(Folder, "plugins", "studio-flow");
        var target = Path.Join(Home, "plugins", "cache", "studio-flow-local", "studio-flow", Version);
        foreach (var path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var file = Path.Join(target, Path.GetRelativePath(source, path));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.Copy(path, file);
        }
    }

    public SetupCodex Adapter(string? directory = null, int port = 5311) => new(Folder, directory ?? root, port, link =>
    {
        Links.Add(link);
        return Desktop;
    },
        () => this, _ => Task.FromResult(Healthy));

    public Task<JsonElement> Connect(string folder, CancellationToken ct)
    {
        if (!Connected || folder != Folder)
        {
            throw new IOException("Test peer offline.");
        }

        return Task.FromResult(JsonSerializer.SerializeToElement(new
        {
            codexHome = Home,
            platformFamily = OperatingSystem.IsWindows() ? "windows" : "unix"
        }));
    }

    public void Sent(string invocation, bool withSkill = false, bool existing = false)
    {
        if (!existing)
        {
            Thread = Guid.NewGuid();
        }

        Empty = false;
        Preview = invocation;
        object text = new { type = "text", text = invocation };
        History = withSkill ? [text, new { type = "skill", name = SetupCodex.Skill, path = Skill }] : [text];
    }

    public Task<JsonElement> Call(string method, object parameters, CancellationToken ct)
    {
        var args = JsonSerializer.SerializeToElement(parameters);
        Calls.Add((method, args));
        if (method is "thread/read" or "thread/turns/list" &&
            args.GetProperty("threadId").GetGuid() != Thread)
        {
            throw new IOException("Wrong conversation.");
        }

        if (method == "thread/read" && ThreadUnavailable)
        {
            throw new IOException("This conversation is not available here.");
        }

        object skill = new
        {
            name = SetupCodex.Skill,
            pluginId = "studio-flow@studio-flow-local",
            scope = WrongScope ? "repo" : "user",
            path = OtherSkill ?? Skill,
            enabled = Enabled
        };
        var turns = Empty ? Array.Empty<object>() : new object[]
        {
            new
            {
                id = Turn,
                itemsView = "full",
                status = CompleteTurn ? FirstStatus : "inProgress",
                items = ItemsMissing ? [] : new object[]
                {
                    new { type = "userMessage", content = History ?? [] },
                    new { type = "commandExecution", cwd = Folder, command = Command ?? Read, status = "completed",
                        exitCode = 0, aggregatedOutput = GuideOutput ?? File.ReadAllText(Guide) },
                    new { type = "agentMessage", text = Reply }
                }
            }
        };
        object response = method switch
        {
            "account/read" => new { account = SignedIn ? new { type = "chatgpt" } : null, userId = User },
            "skills/list" => new { data = new[] { new { cwd = OtherFolder ?? Folder, skills = Installed ? new[] { skill } : [], errors = Array.Empty<string>() } } },
            "thread/read" => new
            {
                thread = new
                {
                    id = Thread,
                    cwd = ChatCwd ?? Folder,
                    preview = Preview,
                    ephemeral = Ephemeral,
                    source = Source,
                    forkedFromId = Forked ? Guid.NewGuid().ToString() : null,
                    createdAt = Old ? 1L : DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    status = new { type = Busy ? "active" : "notLoaded" },
                    turns = args.GetProperty("includeTurns").GetBoolean() ? turns : []
                }
            },
            "thread/turns/list" when Lag => throw new IOException("Native history not ready"),
            "thread/turns/list" => Page(args, [.. turns, .. Later]),
            _ => throw new InvalidOperationException("Setup tried to start work or inspect another conversation: " + method)
        };
        return Task.FromResult(JsonSerializer.SerializeToElement(response));
    }

    private object Page(JsonElement args, object[] turns)
    {
        if (Missing || turns.Length == 0)
        {
            return new { data = Array.Empty<object>() };
        }

        var desc = args.GetProperty("sortDirection").GetString() == "desc";
        var cursor = args.GetProperty("cursor").GetString();
        var index = cursor is null ? (desc ? turns.Length - 1 : 0) : int.Parse(cursor.AsSpan("at-".Length));
        if (index < 0 || index >= turns.Length)
        {
            throw new IOException("History is incomplete.");
        }

        var next = desc ? index - 1 : index + 1;
        return new
        {
            data = new[] { turns[index] },
            nextCursor = next >= 0 && next < turns.Length ? $"at-{next}" : null,
            backwardsCursor = $"at-{index}"
        };
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
