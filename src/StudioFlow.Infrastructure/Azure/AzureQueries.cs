using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using StudioFlow.Application.Projects;

namespace StudioFlow.Infrastructure.Azure;

// Board and publication transports share the project identity and reject redirects.
public sealed class AzureQueries(HttpClient client, IEntraAccess access)
{
    internal const int ResponseLimit = 16 * 1024 * 1024;

    public static HttpClient Http() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(25),
        MaxResponseContentBufferSize = ResponseLimit
    };

    internal AzureQueries Using(IEntraAccess session) => new(client, session);

    internal Task<JsonElement> CreatePullRequest(Scope scope, Guid repository, object payload, CancellationToken ct) =>
        Query(scope, $"{scope.Url}/_apis/git/repositories/{repository}/pullrequests?api-version=7.1", payload, ct);

    public Task<JsonElement> Get(Scope scope, string url, CancellationToken ct) => Query(scope, url, null, ct);

    public Task<JsonElement> Search(Scope scope, string wiql, CancellationToken ct) =>
        Query(scope, $"{scope.TeamUrl}/_apis/wit/wiql?api-version=7.1", new { query = wiql }, ct);

    public Task<JsonElement> Batch(Scope scope, int[] ids, CancellationToken ct) =>
        Query(scope, $"{scope.Url}/_apis/wit/workitemsbatch?api-version=7.1",
            new Dictionary<string, object> { ["ids"] = ids, ["$expand"] = "Relations", ["errorPolicy"] = "Fail" }, ct);

    internal async Task<JsonElement> Query(Scope scope, string url, object? body, CancellationToken ct, bool complete = false)
    {
        var bytes = await Read(scope, url, body, ct, complete: complete);
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = body is not byte[] });
            return document.RootElement.Clone();
        }
        catch (JsonException) when (body is byte[])
        {
            throw new FlowException("Azure returned an invalid upload response.");
        }
        catch (JsonException)
        {
            throw new FlowException("Azure DevOps returned an unexpected response. Check the organization and sign-in.");
        }
    }

    internal async Task<Guid> ProjectId(Scope scope, CancellationToken ct)
    {
        var org = $"https://dev.azure.com/{Uri.EscapeDataString(scope.Organization)}";
        var project = await Get(scope, $"{org}/_apis/projects/{Uri.EscapeDataString(scope.Project)}?api-version=7.1", ct);
        if (!scope.Project.Equals(project.Text("name"), StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParse(project.Text("id"), out var id) || id == Guid.Empty)
        {
            throw new FlowException("Cannot confirm the registered Azure project.");
        }
        return id;
    }

    public async Task<string> Attachment(Scope scope, string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length != 0 ||
            !Guid.TryParseExact(uri.Segments[^1], "D", out var id) || id == Guid.Empty)
        {
            throw new FlowException("Expected an Azure DevOps attachment.");
        }

        var path = uri.GetLeftPart(UriPartial.Path);
        var org = $"https://dev.azure.com/{Uri.EscapeDataString(scope.Organization)}";
        var route = $"/_apis/wit/attachments/{id}";
        if (!path.Equals(scope.Url + route, StringComparison.OrdinalIgnoreCase) &&
            !path.Equals(org + route, StringComparison.OrdinalIgnoreCase) &&
            (!path.StartsWith(org + "/", StringComparison.OrdinalIgnoreCase) ||
             !path.Equals($"{org}/{await ProjectId(scope, ct)}{route}", StringComparison.OrdinalIgnoreCase)))
        {
            throw new FlowException("The attachment does not belong to the registered Azure project.");
        }

        // Resolve by ID in the selected project. Never follow a ticket-supplied query or redirect.
        var bytes = await AttachmentBytes(scope, scope.Url + route + "?api-version=7.1", ct);
        if (bytes.Length > 2_000_000)
        {
            throw new FlowException("The linked document exceeds the preview limit.");
        }

        return System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
    }

    internal Task<byte[]> AttachmentBytes(Scope scope, string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !uri.AbsolutePath.Contains("/_apis/wit/attachments/", StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParse(uri.Segments.Last(), out _))
        {
            throw new FlowException("Expected an Azure DevOps attachment.");
        }

        return Read(scope, url, null, ct);
    }

    // Constructed only from a registered repository, verified PR number and tested commit.
    internal Task<byte[]> PullAttachmentBytes(Scope scope, string url, CancellationToken ct) => Read(scope, url, null, ct);

    internal async Task PatchStory(Scope scope, int id, object[] operations, CancellationToken ct) =>
        _ = await Read(scope, $"{scope.Url}/_apis/wit/workitems/{id}?api-version=7.1", operations, ct, patch: true);

    private async Task<byte[]> Read(Scope scope, string url, object? body, CancellationToken ct, bool patch = false, bool complete = false)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "dev.azure.com"
            || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Segments.Length < 3
            || !Uri.UnescapeDataString(uri.Segments[1].TrimEnd('/')).Equals(scope.Organization, StringComparison.OrdinalIgnoreCase))
        {
            throw new FlowException("Only the configured Azure DevOps Services organization can receive this request.");
        }

        using var request = new HttpRequestMessage(patch ? HttpMethod.Patch : body is null ? HttpMethod.Get : HttpMethod.Post, uri);
        if (body is byte[] bytes)
        {
            request.Content = new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } };
        }
        else if (body is not null)
        {
            request.Content = JsonContent.Create(body,
            patch ? new MediaTypeHeaderValue("application/json-patch+json") : null);
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await access.Get(scope.Tenant, ct));
        request.Headers.Add("X-TFS-FedAuthRedirect", "Suppress");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Redirect)
            {
                access.Forget(scope.Tenant);
                if (response.StatusCode == HttpStatusCode.Redirect && body is byte[])
                {
                    // A redirect after an upload does not prove the server rejected the bytes.
                    throw new FlowException("Azure DevOps redirected the upload. Check the scoped session and original response.");
                }

                var operation = $"{request.Method} {uri.AbsolutePath.Split("/_apis/").Last()}";
                var help = response.StatusCode == HttpStatusCode.Forbidden
                    ? "Check permission for this operation in the registered directory."
                    : "Check the scoped Azure CLI session for the registered directory.";
                throw new FlowException($"Azure DevOps denied {operation} ({(int)response.StatusCode}). {help}", denied: true);
            }
            if (patch && response.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict or HttpStatusCode.BadRequest)
            {
                throw new FlowException("The story changed or the board rejected the update. Verify the live column and revision before resuming.", denied: true);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new FlowException($"Azure DevOps returned HTTP {(int)response.StatusCode} for {uri.AbsolutePath.Split("/_apis/").Last()}. Check the selected team, scope and permissions.");
            }

            if (complete && (response.Headers.Contains("x-ms-continuationtoken") || response.Headers.Contains("x-ms-continuation-token")))
            {
                throw new FlowException("Only part of the PR data was returned. Confirm all required entries before continuing.");
            }

            if (response.Headers.Age is { TotalSeconds: > 30 })
            {
                throw new FlowException("Azure DevOps returned stale data. Refresh the team connection.");
            }

            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FlowException("Azure DevOps timed out. Check the connection.");
        }
        catch (HttpRequestException)
        {
            throw new FlowException("Azure DevOps could not be reached. Check the network.");
        }
    }
}

internal static class AzureFields
{
    public static string Need(this JsonElement value, string name) =>
        value.Text(name) ?? throw new FlowException($"Azure DevOps did not return {name}. Check the board mapping.");
}
