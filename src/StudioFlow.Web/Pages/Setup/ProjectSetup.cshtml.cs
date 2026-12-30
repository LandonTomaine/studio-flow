using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.FinishSetup;
using StudioFlow.Infrastructure;

namespace StudioFlow.Web.Pages;

public sealed class ProjectSetupModel(Studio studio) : PageModel
{
    public SetupStatus State { get; private set; } = null!;
    public string? Error { get; private set; }

    public Ticket? Linked { get; private set; }
    public string? LinkError { get; private set; }

    public async Task OnGetAsync([FromRoute] string key, CancellationToken ct)
    {
        State = studio.Setup.Status(key);
        ViewData["Workspace"] = State.Project;
        ViewData["Tab"] = "Setup";
        ViewData["Title"] = "Project Setup";
        if (State.Project.Tracking?.Id is int id && !Request.Headers.ContainsKey("X-StudioFlow-Live"))
        {
            Linked = await studio.SetupStory.Find(State.Project, id, ct);
        }
    }

    public async Task<IActionResult> OnPostTrackAsync([FromRoute] string key, [FromForm] string stamp,
        [FromForm] string choice, [FromForm] string? story, CancellationToken ct)
    {
        if (Request.Form["stamp"].Count != 1 || Request.Form["choice"].Count != 1 ||
            Request.Form["story"].Count > 1 || choice is not ("link" or "skip"))
        {
            return BadRequest();
        }

        try
        {
            int? id = choice == "skip" ? null : int.TryParse(story, out int parsed) ? parsed : 0;
            await studio.SetupStory.Attach(studio.Setup.Status(key), stamp, id, ct);
            return LocalRedirect($"/projects/{key}/setup");
        }
        catch (FlowException error)
        {
            await OnGetAsync(key, ct);
            LinkError = error.Message;
            return Page();
        }
    }

    public async Task<IActionResult> OnPostAsync([FromRoute] string key, [FromForm] string stamp,
        [FromForm] Dictionary<string, string?> paths, CancellationToken ct)
    {
        if (!ModelState.IsValid || Request.Form["stamp"].Count != 1 ||
            Request.Form.Keys.Any(k => k.StartsWith("paths[", StringComparison.OrdinalIgnoreCase) && Request.Form[k].Count != 1))
        {
            return BadRequest();
        }

        try
        {
            await studio.Setup.Save(key, stamp, paths.ToDictionary(p => p.Key, p => p.Value?.Trim() ?? ""), ct);
            TempData["Notice"] = "Project settings saved on this computer. No repo files changed.";
            return LocalRedirect($"/projects/{key}/setup");
        }
        catch (FlowException error)
        {
            await OnGetAsync(key, ct);
            Error = error.Message;
            return Page();
        }
    }
}
