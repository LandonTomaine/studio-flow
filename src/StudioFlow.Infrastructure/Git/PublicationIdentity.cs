using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.PublishStory;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Azure;

namespace StudioFlow.Infrastructure.Git;

public sealed partial class DeliveryRepository
{
    private sealed record Publisher(Guid User, Guid Project, Guid Repo, string Url, string Fingerprint);

    // Use a single short-lived CLI result for this operation. Refreshing or changing
    // identity requires a new preflight, never a fallback inside a Git/PR request.
    private sealed class BoundAccess(IEntraAccess source, Guid directory, string bearer) : IEntraAccess
    {
        public Task<string> Get(Guid tenant, CancellationToken ct) =>
            tenant == directory ? Task.FromResult(bearer) : throw Denied();

        public void Forget(Guid tenant) => source.Forget(tenant);
    }

    private static FlowException Denied() => new(PublishStory.SignIn, denied: true);

    private async Task<(DeliveryRepository Session, Publisher Actor)> Connect(Workspace project, Run run, CancellationToken ct)
    {
        var scope = project.Map.Scope;
        var (name, root) = Repo(project, run.Remote);
        if (run.Policy?.Scope != scope || project.Key != run.Project ||
            project.Map.Targets.SingleOrDefault(t => t.Name == run.Target)?.Remote != run.Remote)
        {
            throw Denied();
        }

        var token = await auth.Get(scope.Tenant, ct);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw Denied();
        }

        var pinned = new BoundAccess(auth, scope.Tenant, token);
        var bound = api.Using(pinned);
        var who = await bound.Get(scope, $"{Organization(scope)}/_apis/connectionData?connectOptions=0&lastChangeId=-1&lastChangeId64=-1&api-version=7.1-preview.1", ct);
        var repo = await bound.Get(scope, root + "?api-version=7.1", ct);
        var actor = Identify(scope, name, who, repo);
        if (run.Publisher is not null && run.Publisher != actor.Fingerprint)
        {
            throw Denied();
        }

        return (new DeliveryRepository(checkout, pinned, bound) { Git = Git }, actor);
    }

    private static string Organization(Scope scope) => $"https://dev.azure.com/{Uri.EscapeDataString(scope.Organization)}";

    private static Guid Identity(JsonElement row, string name = "id") =>
        Guid.TryParse(row.Text(name), out var id) && id != Guid.Empty ? id : throw Denied();

    internal static string VerifiedAccount(Scope scope, string name, JsonElement who, JsonElement repo) =>
        Identify(scope, name, who, repo).Fingerprint;

    private static Publisher Identify(Scope scope, string name, JsonElement who, JsonElement repo)
    {
        var user = who.Part("authenticatedUser");
        var effective = who.Part("authorizedUser");
        var id = Identity(user);
        var org = Identity(who, "instanceId");
        var project = Identity(repo.Part("project"));
        var repository = Identity(repo);
        var url = $"{scope.Url}/_git/{Uri.EscapeDataString(repo.Need("name"))}";
        if (Identity(effective) != id || user.Part("isActive").ValueKind != JsonValueKind.True ||
            effective.Part("isActive").ValueKind == JsonValueKind.False || repo.Part("isDisabled").ValueKind == JsonValueKind.True ||
            !scope.Project.Equals(repo.Part("project").Text("name"), StringComparison.OrdinalIgnoreCase) ||
            !(name.Equals(repo.Text("name"), StringComparison.OrdinalIgnoreCase) || Guid.TryParse(name, out var key) && key == repository) ||
            !url.Equals(repo.Text("webUrl"), StringComparison.OrdinalIgnoreCase))
        {
            throw Denied();
        }

        return new(id, project, repository, url, Digest.Of($"{scope.Tenant:D}/{org:D}/{project:D}/{repository:D}/{id:D}"));
    }

    private async Task Permissions(Scope scope, Publisher actor, bool createBranch, CancellationToken ct)
    {
        const string gitNamespace = "2e9eb7ed-3c0a-47d4-87c1-0ffdd275fd87";
        var target = Uri.EscapeDataString($"repoV2/{actor.Project:D}/{actor.Repo:D}");
        // Git Repositories: GenericRead, GenericContribute, PullRequestContribute, CreateBranch.
        foreach (var bit in createBranch ? new[] { 2, 4, 16384, 16 } : new[] { 2, 4, 16384 })
        {
            var result = await api.Get(scope,
                $"{Organization(scope)}/_apis/permissions/{gitNamespace}/{bit}?tokens={target}&alwaysAllowAdministrators=true&api-version=7.1-preview.1", ct);
            if (result.ValueKind != JsonValueKind.True)
            {
                throw Denied();
            }
        }
    }
}
