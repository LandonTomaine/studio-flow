using System.Text.Json;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;
using StudioFlow.Application.Projects.RegisterProject;
using StudioFlow.Infrastructure.Git;

namespace StudioFlow.Infrastructure.Azure;

// A fresh CLI session at registration detects a changed sign-in.
internal sealed class SetupAccess(Func<AzureQueries>? connect, TimeProvider clock) : ISetupAccess
{
    public async Task<SetupProof> Inspect(Scope scope, string[] remotes, CancellationToken ct)
    {
        if (scope.Board != "Stories" || connect is null)
        {
            throw new FlowException("Choose this project's team Stories board.");
        }

        RegisterProject.CheckScope(scope);
        var repos = remotes.ToDictionary(remote => remote, remote => Repository(scope, remote));
        var api = connect();
        try
        {
            var org = "https://dev.azure.com/" + Uri.EscapeDataString(scope.Organization);
            var who = await api.Get(scope, org + "/_apis/connectionData?connectOptions=0&lastChangeId=-1&lastChangeId64=-1&api-version=7.1-preview.1", ct);
            var user = who.Part("authenticatedUser");
            var account = user.Text("providerDisplayName") ?? user.Text("customDisplayName") ?? user.Text("displayName");
            if (string.IsNullOrWhiteSpace(account) || account.Length > 200 || account.Any(char.IsControl))
            {
                throw new FlowException("Check which Azure DevOps account is signed in for this project.");
            }

            var branches = new Dictionary<string, string>();
            var identities = new List<string>();
            Guid? project = null;
            foreach (var (origin, name) in repos)
            {
                var repo = await api.Get(scope, scope.Url + "/_apis/git/repositories/" + Uri.EscapeDataString(name) + "?api-version=7.1", ct);
                string identity;
                try
                {
                    identity = DeliveryRepository.VerifiedAccount(scope, name, who, repo);
                }
                catch (FlowException ex) when (ex.Denied)
                {
                    throw new FlowException("Azure DevOps couldn’t confirm this account and repo. Check the project’s Azure directory, then repo access.", denied: true);
                }
                var projectId = repo.Part("project").GetProperty("id").GetGuid();
                project ??= projectId;
                if (projectId != project)
                {
                    throw new FlowException("Choose repositories from the same Azure DevOps project.");
                }

                var head = repo.Need("defaultBranch");
                if (!head.StartsWith("refs/heads/", StringComparison.Ordinal) || !RegisterProject.BranchName(head[11..]))
                {
                    throw new FlowException("Choose a repository with a default branch and an initial commit.");
                }

                branches.Add(origin, head[11..]);
                identities.Add(Digest.Of(origin, identity, head));
            }

            var board = await new TeamBoard(api, clock).Definition(scope, ct);
            if (board.Id == Guid.Empty)
            {
                throw new FlowException("Check the team board in Azure DevOps.");
            }

            var stamp = Digest.Of([.. identities, board.Id.ToString(), board.Field, board.Area, board.Iteration, board.IncludeChildren.ToString()]);
            return new(account, stamp, branches);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new FlowException("Azure DevOps didn’t confirm the repositories and board. Check the team URL and try again.");
        }
    }

    internal static string Repository(Scope scope, string origin)
    {
        string prefix = scope.Url + "/_git/";
        var name = origin.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? Uri.UnescapeDataString(origin[prefix.Length..]) : "";
        if (!RegisterProject.SafeRelative(name) || name.IndexOfAny(['/', '\\']) >= 0 ||
            !origin.Equals(prefix + Uri.EscapeDataString(name), StringComparison.OrdinalIgnoreCase))
        {
            throw new FlowException("Choose Azure Repos HTTPS clones from this board’s project.");
        }

        return name;
    }
}
