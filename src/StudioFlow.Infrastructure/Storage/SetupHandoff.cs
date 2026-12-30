using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;
using StudioFlow.Infrastructure.Codex;

namespace StudioFlow.Infrastructure.Storage;

// The Codex helper can read the selected profile but writes only in the Studio Flow workspace.
// The site owns the session lock, App Server connection, verification and saved review.
public sealed class SetupHandoff
{
    private sealed record Request(Guid Id, DateTimeOffset Created, Guid Thread, Guid? Draft, ProjectChoice? Choice);
    private sealed record Reply(Guid Id, string? Problem);

    private readonly string folder;
    private readonly string data;
    private readonly string name;
    private Reply? pending;

    internal SetupHandoff(string folder, string data, int port)
    {
        this.folder = folder;
        this.data = data;
        name = $".local/setup-{Digest.Of(data, port.ToString())}.request";
    }

    internal string Inbox => LocalFiles.Under(folder, name);
    private string Receipt => LocalFiles.Under(data, "setup/helper-reply.json");

    private Reply? LastReply()
    {
        // A stale, unreadable or locked reply cannot confirm a new request.
        var path = Receipt;
        try
        {
            return LocalFiles.Optional<Reply>(path);
        }
        catch (FlowException)
        {
            return null;
        }
    }

    // A packet belongs to one exact snapshot, including its private account binding and random draft.
    // The stamp guards against stale or altered requests. Only native verification can link a conversation.
    private byte[] Stamp(ReadOnlySpan<byte> body) => HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(LocalFiles.ReadText(LocalFiles.Under(data, "setup/active.json"))), body);

    public static Task Submit(Guid? draft, ProjectChoice? choice, CancellationToken ct)
    {
        if (BootstrapChat.FindCheckout() is not { } folder || Path.GetRelativePath(folder, Environment.CurrentDirectory) != ".")
        {
            throw new FlowException("Open the original Studio Flow folder for this setup.");
        }

        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("CODEX_THREAD_ID"), "D", out var thread) || thread == Guid.Empty)
        {
            throw new FlowException("Return to the original local setup conversation.");
        }

        if (Environment.GetEnvironmentVariable("STUDIOFLOW_DATA") is not { } data || !Path.IsPathFullyQualified(data) ||
            data.StartsWith(@"\\", StringComparison.Ordinal) || data.StartsWith("//", StringComparison.Ordinal) ||
            !int.TryParse(Environment.GetEnvironmentVariable("STUDIOFLOW_PORT"), out var port) || port is < 1024 or > 65535)
        {
            throw new FlowException("Use the site and folder from the original setup.");
        }

        data = Path.GetFullPath(data);
        var current = LocalFiles.Optional<SetupSession>(LocalFiles.Under(data, "setup/active.json"));
        if (current is null || draft is not null && current.Draft?.Id != draft ||
            current.Thread != Guid.Empty && current.Thread != thread || current.PendingThread is Guid reserved && reserved != thread)
        {
            throw new FlowException("Return to the original setup conversation.");
        }

        if (current.Draft is { } original)
        {
            var path = LocalFiles.Under(data, $"setup/draft-{original.Id:N}.json");
            if (Path.GetRelativePath(folder, original.Folder) != "." || Path.GetRelativePath(path, original.Reference) != "." ||
                LocalFiles.Read<JsonElement>(path) is not { ValueKind: JsonValueKind.Object } facts ||
                !facts.TryGetProperty("site", out var site) || site.ValueKind != JsonValueKind.String ||
                !site.ValueEquals($"http://127.0.0.1:{port}"))
            {
                throw new FlowException("Use the original Studio Flow site and folder for this setup.");
            }
        }
        return new SetupHandoff(folder, data, port).Send(thread, draft, choice, ct);
    }

    internal async Task Send(Guid thread, Guid? draft, ProjectChoice? choice, CancellationToken ct)
    {
        var request = new Request(Guid.NewGuid(), DateTimeOffset.UtcNow, thread, draft, choice);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(request, LocalFiles.Json);
        var tag = Stamp(bytes);
        Directory.CreateDirectory(Path.GetDirectoryName(Inbox)!);
        using var packet = new FileStream(Inbox, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
            4096, FileOptions.DeleteOnClose);
        packet.Write(tag);
        packet.Write(bytes);
        packet.Flush();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(75));
        try
        {
            while (true)
            {
                if (LastReply() is { } reply && reply.Id == request.Id)
                {
                    if (reply.Problem is { } problem)
                    {
                        throw new FlowException(problem);
                    }

                    return;
                }
                await Task.Delay(200, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FlowException("Studio Flow didn’t reply. Reopen the same site and check this conversation again.");
        }
    }

    public async Task Receive(BootstrapProject bootstrap, CancellationToken ct)
    {
        if (!File.Exists(Path.Join(folder, name)))
        {
            pending = null;
            return;
        }
        // Saving a link or review changes the signed snapshot. Retry only its receipt if Windows held it open.
        if (pending is not null)
        {
            SaveReply();
            return;
        }
        byte[] packet;
        using (var input = new FileStream(Inbox, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (input.Length is <= 32 or > 131072)
            {
                return;
            }

            packet = new byte[input.Length];
            input.ReadExactly(packet);
        }
        if (!CryptographicOperations.FixedTimeEquals(packet.AsSpan(0, 32), Stamp(packet.AsSpan(32))))
        {
            return;
        }

        var request = JsonSerializer.Deserialize<Request>(packet.AsSpan(32), LocalFiles.Json);
        if (request is null || request.Id == Guid.Empty || request.Thread == Guid.Empty ||
            request.Id == LastReply()?.Id ||
            DateTimeOffset.UtcNow - request.Created > TimeSpan.FromSeconds(75) || request.Created > DateTimeOffset.UtcNow)
        {
            return;
        }

        string? problem = null;
        try
        {
            if (request is { Draft: Guid draft, Choice: null })
            {
                await bootstrap.Link(request.Thread, draft, ct);
            }
            else if (request is { Draft: null, Choice: { } choice })
            {
                await bootstrap.Propose(request.Thread, choice, ct);
            }
            else
            {
                throw new FlowException("Check the setup request in the original conversation.");
            }
        }
        catch (FlowException error)
        {
            problem = error.Message;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            problem = "The setup check timed out. Try again in this conversation.";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or JsonException or IOException
            or UnauthorizedAccessException or KeyNotFoundException or HttpRequestException)
        {
            problem = "Studio Flow couldn’t verify the setup. Check the site and try again in this conversation.";
        }
        pending = new Reply(request.Id, problem);
        SaveReply();
    }

    private void SaveReply()
    {
        LocalFiles.Write(Receipt, pending!);
        pending = null;
    }
}
