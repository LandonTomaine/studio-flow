using System.Security.Cryptography;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery.PublishDemo;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Azure;

internal sealed partial class DemoAttachments(AzureQueries api, LocalFiles files) : IDemoAttachments
{
    // No ID means the request might have reached Azure. Never infer a failed upload from a missing link.
    private sealed record Receipt(string Name, Guid? Id);
    private const string Unknown = "Demo upload outcome unknown. Check the original Azure response and ticket attachments. Do not upload again.";

    private static async Task<(string Name, byte[] Bytes, string Hash)> ReadProof(string directory, string file, CancellationToken ct)
    {
        var path = LocalFiles.Under(directory, file);
        var name = Path.GetFileName(path);
        if (Path.GetExtension(name).ToLowerInvariant() is not (".html" or ".txt" or ".md") ||
            !File.Exists(path) || new FileInfo(path).Length is 0 or > AzureQueries.ResponseLimit)
        {
            throw new FlowException("Choose a reviewed HTML, text or Markdown demo up to 16 MiB in this folder.");
        }

        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(path, ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new FlowException("Cannot read the demo. Check file access and close any writer. No upload sent.");
        }
        return (name, bytes, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    public async Task<DemoUpload> Attach(Scope scope, Ticket ticket, string directory, string file, CancellationToken ct)
    {
        var (name, bytes, hash) = await ReadProof(directory, file, ct);
        var org = $"https://dev.azure.com/{Uri.EscapeDataString(scope.Organization)}";
        var projectId = await api.ProjectId(scope, ct);

        var root = $"{org}/{projectId}/_apis/wit/attachments";
        var key = Digest.Of(scope.Tenant.ToString(), projectId.ToString(), ticket.Id.ToString(), hash);
        var record = files.PathFor($"demos/{key}.json");
        var saved = LocalFiles.Optional<Receipt>(record);
        if (saved?.Id is null)
        {
            var existing = ticket.Attachments.Where(a => string.Equals(a.Name, saved?.Name ?? name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (existing.Length > 0)
            {
                if (existing is not [var link] || !Uri.TryCreate(link.Url, UriKind.Absolute, out var uri) ||
                    !Guid.TryParseExact(uri.Segments[^1], "D", out var linked) || linked == Guid.Empty ||
                    !uri.GetLeftPart(UriPartial.Path).Equals($"{root}/{linked}", StringComparison.OrdinalIgnoreCase))
                {
                    throw new FlowException($"Check the existing demo name and project on #{ticket.Id}. No upload sent.");
                }

                return new(link.Name, $"{root}/{linked}", hash);
            }
        }
        if (saved is { Id: null })
        {
            throw new FlowException(Unknown);
        }

        if (saved is null)
        {
            // Reserve both the bytes and ticket filename until Azure returns a usable ID.
            var operation = Digest.Of(scope.Tenant.ToString(), projectId.ToString(), ticket.Id.ToString(), name.ToUpperInvariant());
            var pending = files.PathFor($"demos/{operation}.pending");
            if (File.Exists(pending))
            {
                throw new FlowException(Unknown);
            }
            LocalFiles.Write(pending, hash, overwrite: false);
            LocalFiles.Write(record, new Receipt(name, null), overwrite: false);
            try
            {
                var upload = await api.Query(scope, $"{root}?fileName={Uri.EscapeDataString(name)}&api-version=7.1", bytes, ct);
                // Azure may return a URL with ?fileName=. Use the ID and our own scoped endpoint.
                if (!Guid.TryParseExact(upload.Text("id"), "D", out var id) || id == Guid.Empty)
                {
                    throw new FlowException("Azure did not return a valid attachment ID.");
                }

                saved = new(name, id);
                LocalFiles.Write(record, saved);
                File.Delete(pending);
            }
            catch (FlowException error) when (saved is null && error.Denied)
            {
                File.Delete(record);
                File.Delete(pending);
                throw new FlowException($"Demo upload denied. {error.Message}", denied: true);
            }
            catch (FlowException error)
            {
                var help = saved is null ? Unknown : $"Keep attachment ID {saved.Id} and verify it manually. Do not upload again.";
                throw new FlowException($"{error.Message} {help}");
            }
        }

        if (saved.Id == Guid.Empty)
        {
            throw new FlowException(Unknown);
        }

        var demo = new DemoUpload(saved.Name, $"{root}/{saved.Id}", hash);
        if (Linked(ticket, demo))
        {
            return demo;
        }

        await Download(scope, demo, ct);
        try
        {
            await api.PatchStory(scope, ticket.Id, [
                new { op = "test", path = "/rev", value = ticket.Rev },
                new { op = "add", path = "/relations/-", value = new { rel = "AttachedFile", url = demo.Url } }
            ], ct);
        }
        catch (FlowException error)
        {
            throw new FlowException($"Check the demo link on #{ticket.Id}. Attachment {saved.Id} is saved. Reuse it after reconciliation. {error.Message}", error.Denied);
        }
        return demo;
    }

    public async Task<string> Verify(Workspace project, Ticket ticket, DemoUpload demo, DemoPull? pull, CancellationToken ct)
    {
        var scope = project.Map.Scope;
        if (pull is not null)
        {
            if (!ticket.Hyperlinks.Contains(demo.Url) || demo.Url != await PullUrl(project, ticket, pull, ct))
            {
                throw new FlowException($"Check the PR demo link on #{ticket.Id}. Reuse the existing attachment.");
            }
            return await Download(scope, demo, ct, pr: true);
        }
        if (!Linked(ticket, demo))
        {
            throw new FlowException($"Demo link unverified on #{ticket.Id}. Check the ticket and reuse the saved attachment.");
        }

        return await Download(scope, demo, ct);
    }

    private static bool Linked(Ticket ticket, DemoUpload demo)
    {
        var links = ticket.Attachments.Where(a => a.Url.Split('?')[0].Equals(demo.Url, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (links.Length == 0)
        {
            return false;
        }

        if (links.Length != 1 || links[0].Name != demo.Name)
        {
            throw new FlowException($"Check the ambiguous demo attachment on #{ticket.Id}. Do not upload again.");
        }

        return true;
    }

    private async Task<string> Download(Scope scope, DemoUpload demo, CancellationToken ct, bool pr = false)
    {
        var url = pr ? demo.Url : $"{demo.Url}?fileName={Uri.EscapeDataString(demo.Name)}&api-version=7.1";
        try
        {
            var actual = pr ? await api.PullAttachmentBytes(scope, url, ct) : await api.AttachmentBytes(scope, url, ct);
            if (Convert.ToHexString(SHA256.HashData(actual)) != demo.Sha256)
            {
                throw new FlowException("The downloaded bytes differ. Check the file and use a distinct name for a new revision.");
            }

            return url;
        }
        catch (FlowException error)
        {
            throw new FlowException($"Demo download unverified. Inspect the saved attachment before linking or retrying. {error.Message}", error.Denied);
        }
    }
}
