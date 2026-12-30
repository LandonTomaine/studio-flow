using System.Text.Json;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.RegisterProject;

namespace StudioFlow.Infrastructure.Azure;

public sealed class TeamBoard(AzureQueries queries, TimeProvider clock) : ITeamBoard
{
    public Task<Snapshot> Read(Scope scope, CancellationToken ct) => Guard(async () =>
    {
        var board = await Definition(scope, ct);
        var area = board.Area.Replace("'", "''");
        var iteration = board.Iteration.Replace("'", "''");
        var relation = board.IncludeChildren ? "UNDER" : "=";
        var filter = iteration == "*" ? "" : $" AND [System.IterationPath] = '{iteration}'";
        var query = "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project " +
            $"AND [System.WorkItemType] IN ('Feature','User Story','Bug') AND [System.AreaPath] {relation} '{area}'" +
            filter + " ORDER BY [System.Id] DESC";
        var ids = (await queries.Search(scope, query, ct)).Rows("workItems").Select(x => x.GetProperty("id").GetInt32()).ToArray();
        var tickets = new List<Ticket>();
        var prCache = new PullLinks(queries, scope);
        foreach (var group in ids.Chunk(200))
        {
            var rows = (await queries.Batch(scope, group, ct)).Rows();
            if (rows.Length != group.Length)
            {
                throw new FlowException("The team query returned a partial result. Try another sync.");
            }

            foreach (var row in rows)
            {
                var ticket = await Parse(scope, board, row, prCache, ct);
                if (CheckPosition.InScope(ticket, board))
                {
                    tickets.Add(ticket);
                }
            }
        }
        var snapshot = new Snapshot(board, tickets.ToArray(), clock.GetUtcNow());
        if (!tickets.Any(t => t.Deliverable && t.Tests.Length > 0))
        {
            return snapshot;
        }

        // Optional context for browsing only. Delivery checks read Position directly.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var plans = await queries.Get(scope, $"{scope.Url}/_apis/testplan/plans?$top=1&api-version=7.1", timeout.Token);
            if (plans.Part("value").ValueKind == JsonValueKind.Array)
            {
                return snapshot;
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is FlowException or OperationCanceledException)
        {
            // A denied or unavailable plan must not hide the work items or prevent queueing.
        }
        return snapshot with { CaseWarning = "Could not read Test Plans. Confirm coverage with QA. Delivery can continue." };
    });

    public Task<Position> Position(Scope scope, int id, CancellationToken ct) => Guard(async () =>
    {
        var board = await Definition(scope, ct);
        var row = await queries.Get(scope, $"{scope.Url}/_apis/wit/workitems/{id}?$expand=Relations&api-version=7.1", ct);
        var ticket = await Parse(scope, board, row, null, ct);
        return new Position(board, ticket, clock.GetUtcNow());
    });

    public Task<bool> VerifyCase(Scope scope, int caseId, CaseDraft expected, CancellationToken ct) => Guard(async () =>
    {
        var row = await queries.Get(scope, $"{scope.Url}/_apis/wit/workitems/{caseId}?$expand=Relations&api-version=7.1", ct);
        return CaseReceipt.Matches(row, scope.Project, caseId, expected);
    });

    public async Task<string> AttachmentHash(Scope scope, Attachment attachment, CancellationToken ct) =>
        Digest.Of(await queries.Attachment(scope, attachment.Url, ct));

    private static async Task<T> Guard<T>(Func<Task<T>> read)
    {
        try
        {
            return await read();
        }
        catch (Exception ex) when (ex is KeyNotFoundException or FormatException or InvalidOperationException
            or JsonException or ArgumentException or OverflowException)
        {
            throw new FlowException("Cannot verify the Azure DevOps response. Check the selected team board and scope.");
        }
    }

    internal async Task<BoardDefinition> Definition(Scope scope, CancellationToken ct)
    {
        string work = scope.TeamUrl + "/_apis/work/";
        var boardTask = queries.Get(scope, work + "boards/" + Uri.EscapeDataString(scope.Board) + "?api-version=7.1", ct);
        var areaTask = queries.Get(scope, work + "teamsettings/teamfieldvalues?api-version=7.1", ct);
        var iterationTask = queries.Get(scope, work + "teamsettings/iterations?api-version=7.1", ct);
        await Task.WhenAll(boardTask, areaTask, iterationTask);
        var b = await boardTask;
        if (b.Need("name") != scope.Board)
        {
            throw new FlowException("The returned board differs from the configured Stories board.");
        }

        var field = b.Part("fields").Part("columnField").Need("referenceName");
        if (!field.StartsWith("WEF_", StringComparison.Ordinal) || !field.EndsWith("_Kanban.Column", StringComparison.Ordinal))
        {
            throw new FlowException("The team-specific board column field is unavailable.");
        }

        var columns = b.Rows("columns").Select(c => new Column(c.GetProperty("id").GetGuid(), c.Need("name"),
            c.Part("stateMappings").Text("User Story"))
        {
            BugState = c.Part("stateMappings").Text("Bug"),
            IsTerminal = c.Text("columnType") == "outgoing"
        }).ToArray();
        var areas = (await areaTask).Rows("values");
        var area = areas.FirstOrDefault(a => a.Text("value")?.Equals(scope.Area, StringComparison.OrdinalIgnoreCase) == true);
        if (area.ValueKind != JsonValueKind.Object)
        {
            throw new FlowException("The selected area is not configured for this team. Check the team area paths.");
        }

        var sprints = (await iterationTask).Rows();
        var active = sprints.Where(i => i.Part("attributes").Text("timeFrame") == "current").ToArray();
        string? current = active.Length == 1 ? active[0].Need("path") : null;
        var chosen = scope.Iteration == "@current"
            ? current ?? throw new FlowException("The team needs one current iteration. Choose a named sprint or all iterations.")
            : scope.Iteration;
        if (chosen != "*" && !sprints.Any(i => string.Equals(i.Text("path"), chosen, StringComparison.OrdinalIgnoreCase)))
        {
            throw new FlowException("The selected iteration is not configured for this team.");
        }

        string? note = current is null ? "No single current sprint is set." : null;
        var definition = new BoardDefinition(b.GetProperty("id").GetGuid(), field, columns, area.Need("value"),
            area.Part("includeChildren").ValueKind == JsonValueKind.True, chosen, current, note)
        {
            TeamAreas = areas.Select(a => a.Need("value")).ToArray(),
            AreasWithChildren = areas.Where(a => a.Part("includeChildren").ValueKind == JsonValueKind.True)
                .Select(a => a.Need("value")).ToArray(),
            TeamIterations = sprints.Select(i => i.Need("path")).ToArray()
        };
        return definition.DeliveryColumns("User Story") is null
            ? definition with { Note = "Configure Build followed by Validate on the team Stories board. Both need a User Story state." }
            : definition;
    }

    // Resolve the project once per board read, only if the tickets have PR links.
    private sealed class PullLinks(AzureQueries api, Scope scope)
    {
        private readonly Dictionary<string, PullRequest> links = [];
        private Guid? project;

        public async Task<PullRequest?> Read(string url, CancellationToken ct)
        {
            if (links.TryGetValue(url, out var saved))
            {
                return saved;
            }

            var parts = Uri.UnescapeDataString(url["vstfs:///Git/PullRequestId/".Length..]).Split('/');
            if (parts.Length != 3 || !Guid.TryParse(parts[0], out var linkedProject) ||
                !Guid.TryParse(parts[1], out var repo) || repo == Guid.Empty || !int.TryParse(parts[2], out var number) || number <= 0)
            {
                throw new FlowException("Cannot verify a linked Azure Repos PR.");
            }

            project ??= await api.ProjectId(scope, ct);
            if (linkedProject != project)
            {
                return null;
            }

            var data = await api.Get(scope, $"{scope.Url}/_apis/git/repositories/{repo}/pullrequests/{number}?api-version=7.1", ct);
            var repository = data.Part("repository");
            if (data.Number("pullRequestId") != number || repository.GetProperty("id").GetGuid() != repo ||
                repository.Part("project").GetProperty("id").GetGuid() != project)
            {
                throw new FlowException("Azure returned a different PR than the one linked to this ticket.");
            }

            return links[url] = new(repository.Need("name"), number, data.Need("title"), data.Need("status"),
                $"{scope.Url}/_git/{repo}/pullrequest/{number}", data.Part("lastMergeSourceCommit").Text("commitId"));
        }
    }

    private static async Task<Ticket> Parse(Scope scope, BoardDefinition board, JsonElement row,
        PullLinks? cache, CancellationToken ct)
    {
        var fields = row.GetProperty("fields");
        if (!fields.Need("System.TeamProject").Equals(scope.Project, StringComparison.OrdinalIgnoreCase))
        {
            throw new FlowException("Work item belongs to another Azure DevOps project.");
        }

        var attachments = new List<Attachment>();
        var hyperlinks = new List<string>();
        var prs = new List<PullRequest>();
        var tests = new List<int>();
        var parent = fields.Number("System.Parent");
        if (row.Part("relations").ValueKind == JsonValueKind.Array)
        {
            foreach (var rel in row.Rows("relations"))
            {
                var url = rel.Need("url");
                var name = rel.Part("attributes").Text("name");
                var kind = rel.Need("rel");
                if (kind == "Hyperlink")
                {
                    hyperlinks.Add(url);
                }
                if (kind == "AttachedFile" && name is not null)
                {
                    attachments.Add(new(name, url));
                }

                if (int.TryParse(url.Split('/').Last(), out var id))
                {
                    if (kind == "System.LinkTypes.Hierarchy-Reverse")
                    {
                        parent = id;
                    }

                    if (kind == "Microsoft.VSTS.Common.TestedBy-Forward")
                    {
                        tests.Add(id);
                    }
                }
                if (cache is null || kind != "ArtifactLink" || !url.StartsWith("vstfs:///Git/PullRequestId/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (await cache.Read(url, ct) is { } pr)
                {
                    prs.Add(pr);
                }
            }
        }
        return new(row.GetProperty("id").GetInt32(), row.GetProperty("rev").GetInt32(), fields.Need("System.WorkItemType"),
            fields.Need("System.Title"), fields.Need("System.State"), fields.Text(board.Field), fields.Need("System.AreaPath"),
            fields.Need("System.IterationPath"), parent, prs.ToArray(), attachments.ToArray(), tests.ToArray(),
            fields.Text("Microsoft.VSTS.Common.AcceptanceCriteria"))
        { Tags = fields.Text("System.Tags"), Hyperlinks = [.. hyperlinks] };
    }
}
