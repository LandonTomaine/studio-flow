using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery.ControlRunner;
using StudioFlow.Application.Delivery.WorkInCodex;
using StudioFlow.Application.Features;
using StudioFlow.Application.Features.ReadFeature;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure;

namespace StudioFlow.Web.Pages;

public sealed class FeatureModel(Studio studio, IDataProtectionProvider keys) : PageModel
{
    private readonly IDataProtector selection = keys.CreateProtector("StudioFlow.WorkInCodex.v1");
    public bool RunnerEnabled => studio.Runner.Enabled;
    public bool RunnerCanQueue => studio.Runner.CanQueue;
    public bool RunnerOffline => studio.Runner.Status().Mode == Application.Delivery.RunnerMode.Offline;
    public DraftResult? Handoff { get; private set; }
    public string? DraftFolder => studio.ProductFolder;

    private static string Binding(Workspace project, int feature, int story, int revision, string target) =>
        Digest.Of(JsonSerializer.Serialize(new { project.Map, feature, story, revision, target }));

    public string Protect(Ticket story, string target) =>
        selection.Protect(Binding(Workspace, Ticket!.Id, story.Id, story.Rev, target));

    public Workspace Workspace { get; private set; } = null!;
    public BoardView Board { get; private set; } = null!;
    public Ticket? Ticket { get; private set; }
    public FeatureView? View { get; private set; }
    public string? Problem { get; private set; }
    public Application.Delivery.ShowDelivery.QueueOption[] Options { get; private set; } = [];
    public Application.Delivery.ConfigureQueue.QueueMenu? Menu { get; private set; }
    public (string Tone, string Icon, string Text) Signal()
    {
        var view = View!;
        var status = Application.Delivery.ShowDelivery.ShowDelivery.Status(view, Options, Board, RunnerEnabled);
        if (!Board.Connected)
        {
            return ("blocked", "blocked", "Blocked · check the board connection");
        }

        if (view.Git.Problem is not null || Options.Any(o => o.Existing is
        { Stage: Application.Delivery.Stage.Blocked, WaitingForDelivery: false, Held: false } or { PollError: not null }))
        {
            return ("blocked", "blocked", $"Blocked · {status}");
        }

        if (view.Shared && view.Verified("5.4") && !view.Changed && view.Files.Pending is null)
        {
            return view.Files.Shared!.Deliveries.All(d => d.Matches(Board, view.Id))
                ? ("complete", "check", $"Complete · {status}")
                : ("blocked", "blocked", $"Blocked · {status}");
        }

        if (view.Step.Number == "5.2" && Options.Any(o => o.Existing is not null) &&
              Options.All(o => !o.Allowed && o.Existing is not { NeedsAttention: true }))
        {
            return Options.Any(o => o.Existing is { WaitingForDelivery: true })
                ? ("waiting", "waiting", status) : ("progress", "sync", status);
        }

        if (view.Step.Number == "5.2" && Options.Any(o => o.NeedsSetup))
        {
            return ("blocked", "blocked", "Blocked · finish project setup");
        }

        var action = view.Files.Shared is null && view.Files.Pending is null ? "Confirm intake in Codex"
            : view.Shared && !view.Changed && view.Files.Pending is null && view.Step.Number != "5.2"
                  ? NextAction(view.Step.Number) : status;
        return ("waiting", "waiting", $"Waiting for you · {action}");
    }

    private static string NextAction(string step) => step switch
    {
        "1.2" => "Check the project context",
        "1.3" => "Confirm the Azure DevOps Feature",
        "2.1" => "Set the scope",
        "2.2" => "Review the requirements",
        "2.3" => "Share the requirements",
        "3.1" => "Review the design",
        "3.2" => "Confirm the design",
        "4.1" => "Review the ticket drafts",
        "4.2" => "Confirm each ticket’s repo",
        "5.1" => "Review test cases",
        "5.3" => "Review the changes",
        "5.4" => "Check the handoff",
        _ => "Confirm intake in Codex"
    };

    public async Task<IActionResult> OnGetAsync(string key, int? id, CancellationToken ct)
    {
        Workspace = studio.Projects.Get(key);
        ViewData["Workspace"] = Workspace;
        ViewData["Tab"] = "Features";
        ViewData["Title"] = Workspace.Map.Name;
        Board = await studio.Board.Handle(Workspace, false, ct);
        Ticket = id is null ? null : Board.Feature(id.Value);
        if (Ticket is null)
        {
            if (id.HasValue && Board.Connected)
            {
                Problem = $"Feature #{id} is outside the selected team scope.";
            }

            return Page();
        }
        ViewData["Title"] = $"#{Ticket.Id} · {Ticket.Title}";
        if (ProjectMembership.TagIssue(key, Ticket) is string conflict)
        {
            Problem = conflict;
            return Page();
        }
        if (!Request.Headers.ContainsKey("X-StudioFlow-Live") && TempData[$"draft-{key}-{id}"] is string saved)
        {
            Handoff = JsonSerializer.Deserialize<DraftResult>(saved);
        }

        try
        {
            View = await studio.Feature.Handle(Workspace, Ticket.Id, ct);
            Options = await studio.Delivery.Handle(Workspace, View, Board, ct);
            if (RunnerCanQueue && Options.Any(o => o.Allowed))
            {
                Menu = await studio.QueueDefaults.Show(ct, liveUpdate: Request.Headers.ContainsKey("X-StudioFlow-Live"));
            }
        }
        catch (FlowException e)
        {
            Problem = e.Message;
        }
        return Page();
    }

    public IActionResult OnPost() => BadRequest("Choose a Feature action.");

    public async Task<IActionResult> OnPostWorkAsync([FromRoute] string key, [FromRoute] int id,
        [FromForm] int story, [FromForm] int revision, [FromForm] string target, [FromForm] string choice, CancellationToken ct)
    {
        if (!ModelState.IsValid || id <= 0 || story <= 0 || revision <= 0 || string.IsNullOrWhiteSpace(choice))
        {
            return BadRequest();
        }

        try
        {
            var project = studio.Projects.Get(key);
            if (selection.Unprotect(choice) != Binding(project, id, story, revision, target))
            {
                return BadRequest("Refresh the Feature and choose the current story.");
            }

            var result = await studio.Interactive.Handle(project, id, story, revision, target, ct);
            if (result.ExistingRun is Guid run)
            {
                return LocalRedirect($"/projects/{key}/runs/{run:D}");
            }

            TempData[$"draft-{key}-{id}"] = JsonSerializer.Serialize(result);
            return LocalRedirect($"/projects/{key}/features/{id}#story-draft");
        }
        catch (CryptographicException)
        {
            return BadRequest("Refresh this Feature before selecting a story.");
        }
        catch (FlowException e)
        {
            TempData["Notice"] = e.Message;
            return LocalRedirect($"/projects/{key}/features/{id}#notice");
        }
    }

    public async Task<IActionResult> OnPostQueueAsync(string key, int id, int story, int revision, string target, CancellationToken ct)
    {
        if (!RunnerEnabled)
        {
            return BadRequest(ControlRunner.Disabled);
        }

        if (!RunnerCanQueue)
        {
            return BadRequest(ControlRunner.StartFirst);
        }

        if (!ModelState.IsValid || id <= 0 || story <= 0 || revision <= 0 || string.IsNullOrWhiteSpace(target))
        {
            return BadRequest();
        }

        try
        {
            var (ticket, defaults) = QueueForm.ReadTicket(await Request.ReadFormAsync(ct));
            var run = await studio.Queue.Handle(studio.Projects.Get(key), id, story, target, ct, revision, ticket, defaults);
            return LocalRedirect($"/projects/{key}/runs/{run.Id:D}");
        }
        catch (FlowException ex)
        {
            TempData["Notice"] = ex.Message;
            return LocalRedirect($"/projects/{key}/features/{id}#notice");
        }
    }

    public IActionResult OnPostSelect(string key, int id, string[] selected)
    {
        try
        {
            studio.Select.Handle(studio.Projects.Get(key), id, selected);
            TempData["Notice"] = "Selection saved locally for review in Codex. Nothing was approved or published.";
        }
        catch (FlowException e)
        {
            TempData["Notice"] = e.Message;
        }
        return LocalRedirect($"/projects/{key}/features/{id}#cases");
    }

    public async Task<IActionResult> OnPostSyncAsync(string key, int? id, CancellationToken ct)
    {
        await studio.Board.Handle(studio.Projects.Get(key), true, ct);
        return LocalRedirect($"/projects/{key}/features" + (id.HasValue ? $"/{id}" : ""));
    }
}
