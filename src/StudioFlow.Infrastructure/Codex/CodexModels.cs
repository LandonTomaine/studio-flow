using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Azure;

namespace StudioFlow.Infrastructure.Codex;

public sealed class CodexModels : ICodexModels
{
    public async Task<CodexCatalog> List(CancellationToken ct)
    {
        // No thread or model turn for discovery. Use the same CLI as Runner.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await using var server = new AppServer();
            await server.Initialize(AppContext.BaseDirectory, false, deadline.Token);
            return await server.Catalog(deadline.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FlowException("Codex timed out listing models. Check the installation and sign-in, then try again.");
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or JsonException or KeyNotFoundException or UnauthorizedAccessException)
        {
            throw new FlowException("Cannot read the installed Codex models. Check Codex and sign in.");
        }
    }

    internal static async Task<CodexModel[]> Read(Func<string?, Task<JsonElement>> fetch)
    {
        var models = new Dictionary<string, CodexModel>(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var result = await fetch(cursor);
            if (result.Part("data").ValueKind != JsonValueKind.Array)
            {
                throw Invalid();
            }

            foreach (var item in result.Rows("data"))
            {
                if (item.Part("hidden").ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                if (item.Part("hidden").ValueKind != JsonValueKind.False ||
                    item.Part("supportedReasoningEfforts").ValueKind != JsonValueKind.Array ||
                    item.Text("model") is not string model || !ModelChoice.Identifier(model) ||
                    item.Text("displayName") is not { Length: > 0 and <= 128 } name ||
                    VisibleActivity.Clean(name) != name || VisibleActivity.Clean(model) != model)
                {
                    throw Invalid();
                }

                var levels = new List<string>();
                foreach (var entry in item.Rows("supportedReasoningEfforts"))
                {
                    var effort = entry.Text("reasoningEffort");
                    if (!ModelChoice.Identifier(effort) || levels.Contains(effort!))
                    {
                        throw Invalid();
                    }

                    levels.Add(effort!);
                }
                if (!models.TryAdd(model, new(model, name, levels.ToArray())))
                {
                    throw Invalid();
                }
            }
            if (result.Part("nextCursor").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                break;
            }

            cursor = result.Text("nextCursor");
            if (string.IsNullOrWhiteSpace(cursor) || !cursors.Add(cursor) || cursors.Count > 50)
            {
                throw Invalid();
            }
        } while (true);

        if (models.Count == 0)
        {
            throw new FlowException("Codex did not list any available models. Check sign-in and model access.");
        }

        return models.Values.ToArray();

        static FlowException Invalid() => new("Codex returned an incomplete or ambiguous model list. Refresh before selecting a model.");
    }

    internal static Dictionary<string, object> Connection(Run run, Reviewer? reviewer, bool execution)
    {
        var args = NativeReview.Arguments(run, reviewer);
        if (!execution || run.Settings is not { Model: string id } settings)
        {
            return args;
        }

        args["model"] = id;
        if (settings.Effort is string effort)
        {
            args["config"] = new { model_reasoning_effort = effort };
        }

        return args;
    }

    internal static Dictionary<string, object> Turn(Run run, string input)
    {
        if (run.CodexDelivery && run.Policy?.Scope.Tenant is Guid tenant && tenant != Guid.Empty)
        {
            input += $"\nAzure DevOps session (PowerShell, keep in memory)\n$session = az {string.Join(' ', AzureCli.TokenArguments(tenant))} | ConvertFrom-Json";
        }

        if (run.CodexDelivery)
        {
            input += DemoCommand(run);
        }

        var args = new Dictionary<string, object>
        {
            ["threadId"] = run.Thread ?? throw new FlowException("No saved Codex thread."),
            ["input"] = new[] { new { type = "text", text = input } },
            ["summary"] = "concise"
        };
        if (run.Settings?.Model is string model)
        {
            args["model"] = model;
        }

        if (run.Settings?.Effort is string effort)
        {
            args["effort"] = effort;
        }

        return args;
    }

    private static string DemoCommand(Run run)
    {
        const string fallback = "\nDemo helper unavailable. Use the team's direct path.";
        try
        {
            if (BootstrapChat.FindCheckout() is not { } root || BootstrapChat.Helper(root) is not { } cli)
            {
                return fallback;
            }

            var host = BootstrapChat.Host(root);
            if (!File.Exists(cli) || !File.Exists(host) || host.Any(char.IsControl) || cli.Any(char.IsControl))
            {
                return fallback;
            }

            static string Quote(string value) => $"'{value.Replace("'", "''")}'";
            return $"\nOptional PR demo command from RunFolder (replace PR_NUMBER and TESTED_SHA)\n& {Quote(host)} {Quote(cli)} " +
                $"publish-demo {Quote(run.Project)} {run.Feature?.ToString() ?? "-"} {run.Story} 'demo.html' {Quote(run.Target)} PR_NUMBER TESTED_SHA";
        }
        catch (Exception e) when (e is FlowException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return fallback;
        }
    }
}

public sealed partial class AppServer
{
    internal async Task<CodexCatalog> Catalog(CancellationToken ct)
    {
        var models = await CodexModels.Read(cursor => Request("model/list", new { cursor, limit = 100, includeHidden = false }, ct));
        try
        {
            // These calls inspect the same installation and project as the model list.
            // They never refresh sign-in, change config, or create a thread.
            var requirements = await Request("configRequirements/read", new { }, ct);
            var config = await Request("config/read", new { includeLayers = false }, ct);
            var account = await Request("account/read", new { refreshToken = false }, ct);
            var review = await ReviewCatalog.Read(requirements, config, account,
                cursor => Request("experimentalFeature/list", new { cursor, limit = 100 }, ct));
            return new(models, review);
        }
        catch (FlowException)
        {
            return new(models, null);
        }
    }
}
