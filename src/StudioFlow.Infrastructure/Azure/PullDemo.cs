using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery.PublishDemo;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Git;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Azure;

internal sealed partial class DemoAttachments
{
    private sealed record PullReceipt(int? Id);

    // Azure Repos accepts ZIP attachments but rejects raw HTML. Stable bytes let a retry verify an existing upload.
    private static byte[] Package(byte[] html)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("demo.html", CompressionLevel.NoCompression);
            entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var contents = entry.Open();
            contents.Write(html);
        }

        return buffer.ToArray();
    }

    private async Task<string> PullUrl(Workspace project, Ticket ticket, DemoPull pull, CancellationToken ct)
    {
        if (pull.Number <= 0 || pull.Revision.Length is not (40 or 64) || !pull.Revision.All(char.IsAsciiHexDigit) ||
            pull.Revision.All(c => c == '0') || project.Map.Targets.Where(t => t.Name == pull.Target).ToArray() is not [var target])
        {
            throw new FlowException("Specify the registered target, PR number and full tested commit.");
        }

        var (_, repo) = DeliveryRepository.Repo(project, target.Remote);
        var url = $"{repo}/pullrequests/{pull.Number}";
        var review = await DeliveryRepository.CheckLinkedPr(api, project, ticket.Id, new(pull.Number, url) { Target = target }, ct);
        if (review.Pull.Status != "active" || review.Pull.Revision != pull.Revision)
        {
            throw new FlowException("Verify the linked open PR and tested commit. Do not publish proof for an old head.");
        }
        return $"{url}/attachments/demo-{pull.Revision}.zip?api-version=7.1";
    }

    public async Task<DemoUpload> AttachToPull(Workspace project, Ticket ticket, string directory, string file,
        DemoPull pull, CancellationToken ct)
    {
        var (name, html, _) = await ReadProof(directory, file, ct);
        if (name != "demo.html")
        {
            throw new FlowException("Choose the reviewed demo.html for this PR.");
        }
        var url = await PullUrl(project, ticket, pull, ct);
        var scope = project.Map.Scope;
        var bytes = Package(html);
        if (bytes.Length > AzureQueries.ResponseLimit)
        {
            throw new FlowException("Reduce demo.html so the ZIP is at most 16 MiB. No upload sent.");
        }

        var demo = new DemoUpload($"demo-{pull.Revision}.zip", url, Convert.ToHexString(SHA256.HashData(bytes)));
        var index = url[..url.LastIndexOf('/')] + "?api-version=7.1";
        var rows = DeliveryRepository.VerifiedRows(await api.Query(scope, index, null, ct, complete: true));
        var matches = rows.Where(x => demo.Name.Equals(x.Text("displayName"), StringComparison.OrdinalIgnoreCase)).ToArray();
        var record = files.PathFor($"demos/{Digest.Of(scope.Tenant.ToString(), url)}.json");
        var saved = LocalFiles.Optional<PullReceipt>(record);

        // Reserve the commit-specific name before POST. Reconcile an interrupted upload by name and bytes.
        JsonElement entry;
        if (matches is [var found])
        {
            entry = found;
        }
        else if (matches.Length != 0 || saved is not null)
        {
            throw new FlowException("PR demo upload outcome unknown. Check existing PR attachments. Do not upload again.");
        }
        else
        {
            var priorUrl = url.Replace(".zip?", ".html?", StringComparison.Ordinal);
            if (File.Exists(files.PathFor($"demos/{Digest.Of(scope.Tenant.ToString(), priorUrl)}.json")) ||
                rows.Any(row => row.Text("displayName")?.Equals($"demo-{pull.Revision}.html", StringComparison.OrdinalIgnoreCase) == true))
            {
                throw new FlowException("Check the earlier HTML attachment for this commit before publishing a ZIP. No upload sent.");
            }

            LocalFiles.Write(record, new PullReceipt(null), overwrite: false);
            try
            {
                entry = await api.Query(scope, url, bytes, ct);
            }
            catch (FlowException error)
            {
                throw new FlowException($"PR demo upload unverified. Check access and the PR attachment list before retrying. {error.Message}", error.Denied);
            }
        }

        if (entry.Text("displayName") != demo.Name || entry.Number("id") is not int id || id <= 0 ||
            saved?.Id is int previous && previous != id)
        {
            throw new FlowException("Check the PR attachment name and ID. Do not upload again.");
        }
        LocalFiles.Write(record, new PullReceipt(id));
        if (ticket.Hyperlinks.Contains(url))
        {
            return demo;
        }

        await Download(scope, demo, ct, pr: true);
        await PullUrl(project, ticket, pull, ct);
        try
        {
            await api.PatchStory(scope, ticket.Id, [
                new { op = "test", path = "/rev", value = ticket.Rev },
                new { op = "add", path = "/relations/-", value = new { rel = "Hyperlink", url, attributes = new { comment = "Demo" } } }
            ], ct);
        }
        catch (FlowException error)
        {
            throw new FlowException($"Check the demo link on #{ticket.Id}. Reuse the saved PR attachment. {error.Message}", error.Denied);
        }
        return demo;
    }
}
