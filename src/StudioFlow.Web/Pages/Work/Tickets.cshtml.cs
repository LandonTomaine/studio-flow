using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.ConfigureQueue;
using StudioFlow.Application.Delivery.ControlRunner;
using StudioFlow.Application.Delivery.QueueStory;
using StudioFlow.Application.Delivery.WorkInCodex;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Web.Pages;

public sealed class TicketsModel(Studio studio) : PageModel
{
    public Workspace Workspace { get; private set; } = null!;
    public BoardView Board { get; private set; } = null!;
    private BoardView projectBoard = new(null);
    private WorkItemQueuePreview preview = null!;
    public string Filter { get; private set; } = "open";
    public Scope ViewScope { get; private set; } = null!;
    public string[] Areas { get; private set; } = [];
    public string[] Iterations { get; private set; } = [];
    public Ticket[] Items { get; private set; } = [];
    public int OpenCount { get; private set; }
    public int ClosedCount { get; private set; }

    public bool Closed(Ticket item) => WorkItemFilters.Closed(item, Board.Snapshot?.Definition);

    public StoryDraft? Draft { get; private set; }
    public string? DraftFolder => studio.ProductFolder;

    public bool RunnerEnabled => studio.Runner.Enabled;
    public bool RunnerCanQueue => studio.Runner.CanQueue;
    public bool RunnerOffline => studio.Runner.Status().Mode == RunnerMode.Offline;
    public QueueMenu? Menu { get; private set; }
    public SetupGuide? Repos { get; private set; }

    public ReportedPullRequest? ReviewLink(Run? run) => ReportedPullRequest.Read(studio.Files, Workspace, run);

    private Readiness? SetupBlocker() => Repos is null || Repos.Targets.Values.Any(r => r.Ready) ? null :
        Repos.Targets.Count == 1 ? Repos.Targets.Values.Single() :
        new(["Review setup for a code repo before starting."]) { SetupStep = "6.2" };

    public string? QueueSetupStep(string? reason) => SetupBlocker() is { } blocker && blocker.Message == reason
        ? blocker.SetupStep ?? "status" : null;

    public string? ApprovedTarget(Ticket item) => preview.ApprovedTarget(item);

    public string? QueueReason(Ticket ticket) =>
        preview.Reason(ticket, Board, projectBoard, DateTimeOffset.UtcNow) ??
        (ticket.Parent is null ? SetupBlocker()?.Message : null);
    public Dictionary<int, Run> Latest { get; private set; } = [];

    public async Task OnGetAsync(string key, [FromQuery] string? filter, [FromQuery] string? area,
        [FromQuery] string? iteration, CancellationToken ct)
    {
        Workspace = studio.Projects.Get(key);
        preview = studio.PreviewQueue(Workspace);
        if (!Request.Headers.ContainsKey("X-StudioFlow-Live") && TempData[$"story-draft-{key}"] is string draft)
        {
            Draft = JsonSerializer.Deserialize<StoryDraft>(draft);
        }

        ViewData["Workspace"] = Workspace;
        ViewData["Tab"] = ViewData["Title"] = "Work items";
        Filter = WorkItemFilters.Status(filter);
        projectBoard = await studio.Board.Handle(Workspace, false, ct);
        var scope = Workspace.Map.Scope;
        var definition = projectBoard.Snapshot?.Definition;
        ViewScope = WorkItemFilters.Browse(scope, definition, area, iteration);
        Areas = WorkItemFilters.Areas(definition, scope);
        Iterations = WorkItemFilters.Iterations(definition, scope);
        Board = ViewScope == scope ? projectBoard : await studio.Board.Handle(BrowsingWorkspace(), false, ct);
        var workItems = Board.Tickets.Where(t => t.Type != "Feature").ToArray();
        ClosedCount = workItems.Count(Closed);
        OpenCount = workItems.Length - ClosedCount;
        Items = Filter == "all" ? workItems : workItems.Where(t => Closed(t) == (Filter == "closed")).ToArray();
        ViewData["WorkItemFilter"] = Filter;
        ViewData["WorkItemArea"] = ViewScope.Area;
        ViewData["WorkItemIteration"] = ViewScope.Iteration;
        Latest = studio.Runs.List()
            .Where(r => r.Project == key && (r.Policy is null || r.Policy.Scope == Workspace.Map.Scope))
            .GroupBy(r => r.Story).ToDictionary(group => group.Key, group => group.Last());
        if (Items.Any(t => !Closed(t) && t.Parent is null && t.Deliverable &&
            Latest.GetValueOrDefault(t.Id) is not { Stage: not Stage.Closed } && QueueReason(t) is null))
        {
            Repos = await SetupGuide.Check(studio, Workspace, ct);
            if (RunnerEnabled && RunnerCanQueue && Repos.Targets.Values.Any(r => r.Ready))
            {
                Menu = await studio.QueueDefaults.Show(ct, liveUpdate: Request.Headers.ContainsKey("X-StudioFlow-Live"));
            }
        }
    }
    public async Task<IActionResult> OnPostQueueAsync(string key, int story, int revision, string target, CancellationToken ct)
    {
        if (!RunnerEnabled)
        {
            return BadRequest(ControlRunner.Disabled);
        }

        if (!RunnerCanQueue)
        {
            return BadRequest(ControlRunner.StartFirst);
        }

        if (!ModelState.IsValid || story <= 0 || revision <= 0 || string.IsNullOrWhiteSpace(target))
        {
            return BadRequest();
        }

        try
        {
            var (ticket, defaults) = QueueForm.ReadTicket(await Request.ReadFormAsync(ct));
            var run = await studio.Queue.Handle(studio.Projects.Get(key), null, story, target, ct, revision, ticket, defaults);
            return LocalRedirect($"/projects/{key}/runs/{run.Id:D}");
        }
        catch (FlowException e)
        {
            if (e.SetupStep is null)
            {
                TempData["Notice"] = e.Message;
            }

            return LocalRedirect($"/projects/{key}/tickets#item-{story}");
        }
    }
    public async Task<IActionResult> OnPostCasesAsync(string key, int? feature, int story, int revision, CancellationToken ct)
    {
        if (!ModelState.IsValid || feature is <= 0 || story <= 0 || revision <= 0)
        {
            return BadRequest();
        }

        try
        {
            var draft = await studio.Cases.Handle(studio.Projects.Get(key), feature, story, revision, ct);
            TempData[$"story-draft-{key}"] = JsonSerializer.Serialize(draft);
            return LocalRedirect($"/projects/{key}/tickets#story-draft");
        }
        catch (FlowException e)
        {
            TempData["Notice"] = e.Message;
            return LocalRedirect($"/projects/{key}/tickets#notice");
        }
    }

    public async Task<IActionResult> OnPostWorkAsync(string key, int? feature, int story, int revision, string? target,
        CancellationToken ct)
    {
        if (!ModelState.IsValid || feature is <= 0 || story <= 0 || revision <= 0)
        {
            return BadRequest();
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            TempData["Notice"] = $"Choose a code repo for #{story} before starting.";
            return LocalRedirect($"/projects/{key}/tickets#notice");
        }
        try
        {
            var result = await studio.Interactive.Handle(studio.Projects.Get(key), feature, story, revision, target, ct);
            if (result.ExistingRun is Guid run)
            {
                return LocalRedirect($"/projects/{key}/runs/{run:D}");
            }

            TempData[$"story-draft-{key}"] = JsonSerializer.Serialize(result.Draft);
            return LocalRedirect($"/projects/{key}/tickets#story-draft");
        }
        catch (FlowException e)
        {
            TempData["Notice"] = e.Message;
            return LocalRedirect($"/projects/{key}/tickets#notice");
        }
    }
    private Workspace BrowsingWorkspace() => Workspace with { Map = Workspace.Map with { Scope = ViewScope } };

    public async Task<IActionResult> OnPostSyncAsync(string key, [FromQuery] string? filter, [FromQuery] string? area,
        [FromQuery] string? iteration, CancellationToken ct)
    {
        Workspace = studio.Projects.Get(key);
        var registered = await studio.Board.Handle(Workspace, true, ct);
        ViewScope = WorkItemFilters.Browse(Workspace.Map.Scope, registered.Snapshot?.Definition, area, iteration);
        if (ViewScope != Workspace.Map.Scope)
        {
            await studio.Board.Handle(BrowsingWorkspace(), true, ct);
        }

        return RedirectToPage("/Work/Tickets", new { key, filter = WorkItemFilters.Status(filter), area = ViewScope.Area, iteration = ViewScope.Iteration });
    }
}
