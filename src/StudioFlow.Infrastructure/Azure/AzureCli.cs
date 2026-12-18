using System.Collections.Concurrent;
using System.Text.Json;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Processes;

namespace StudioFlow.Infrastructure.Azure;

public interface IEntraAccess
{
    Task<string> Get(Guid tenant, CancellationToken ct);
    void Forget(Guid tenant);
}

public sealed class AzureCli(TimeProvider clock) : IEntraAccess
{
    private const string Resource = "499b84ac-1321-427f-aa17-267ca6975798";
    private readonly ConcurrentDictionary<Guid, (string Token, DateTimeOffset Expires)> cache = new();
    private readonly SemaphoreSlim gate = new(1);

    public void Forget(Guid tenant) => cache.TryRemove(tenant, out _);

    internal static string[] TokenArguments(Guid tenant) =>
        ["account", "get-access-token", "--tenant", tenant.ToString(), "--resource", Resource, "--only-show-errors", "--output", "json"];

    public async Task<string> Get(Guid tenant, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue(tenant, out var active) && active.Expires > clock.GetUtcNow().AddMinutes(3))
            {
                return active.Token;
            }

            var path = Command.Locate(OperatingSystem.IsWindows() ? "az.cmd" : "az");
            if (OperatingSystem.IsWindows() && path is null)
            {
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "Microsoft SDKs", "Azure", "CLI2", "wbin", "az.cmd");
            }

            if (!File.Exists(path))
            {
                throw new FlowException("Azure CLI was not found. Install it or add az to PATH.");
            }

            var args = TokenArguments(tenant);
            var result = OperatingSystem.IsWindows()
                ? await Command.Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/d", "/c", @".\az.cmd", .. args],
                    Path.GetDirectoryName(path), ct, 35)
                : await Command.Run(path, args, null, ct, 35);
            var resultToken = ReadResult(result, tenant, clock.GetUtcNow());
            cache[tenant] = resultToken;
            return resultToken.Token;
        }
        finally
        {
            gate.Release();
        }
    }

    internal static (string Token, DateTimeOffset Expires) ReadResult(CommandResult result, Guid tenant, DateTimeOffset now)
    {
        const string help = "Azure CLI couldn't provide a valid session for the registered directory. Check access there. Sign in only if needed. Leave the default subscription unchanged.";
        try
        {
            if (result.Code != 0)
            {
                throw new FlowException(help, denied: true);
            }

            using var doc = JsonDocument.Parse(result.Output);
            var token = doc.RootElement;
            if (token.GetProperty("tenant").GetGuid() != tenant)
            {
                throw new FlowException("Azure returned a different directory. Check the registered tenant and account. Leave CLI defaults unchanged.", denied: true);
            }

            var value = token.GetProperty("accessToken").GetString();
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new FlowException(help, denied: true);
            }

            if (!token.TryGetProperty("expires_on", out var time) || !time.TryGetInt64(out var epoch) ||
                epoch <= now.AddMinutes(3).ToUnixTimeSeconds() || epoch > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            {
                throw new FlowException(help, denied: true);
            }

            return (value, DateTimeOffset.FromUnixTimeSeconds(epoch));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new FlowException(help, denied: true);
        }
    }
}
