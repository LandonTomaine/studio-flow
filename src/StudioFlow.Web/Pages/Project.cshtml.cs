using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.FinishSetup;
using StudioFlow.Infrastructure;

namespace StudioFlow.Web.Pages;

public sealed class ProjectModel(Studio studio) : PageModel
{
    public SetupStatus Setup { get; private set; } = null!;
    public BoardView Board { get; private set; } = null!;

    public async Task OnGetAsync([FromRoute] string key, CancellationToken ct)
    {
        Setup = studio.Setup.Status(key);
        ViewData["Workspace"] = Setup.Project;
        ViewData["Tab"] = "Home";
        ViewData["Title"] = Setup.Project.Map.Name;
        Board = await studio.Board.Handle(Setup.Project, false, ct);
    }

    public async Task<IActionResult> OnPostDraftAsync([FromRoute] string key, [FromForm] string purpose,
        [FromForm] string source, [FromForm] int? feature, CancellationToken ct)
    {
        if (!ModelState.IsValid || Request.Form["purpose"].Count != 1 || Request.Form["source"].Count != 1 ||
            Request.Form["feature"].Count > 1 || (source, purpose) is not (("home", "ticket" or "new-feature")
            or ("tickets", "ticket") or ("features", "new-feature" or "workflow") or ("setup", "setup-story")))
        {
            return BadRequest();
        }

        var project = studio.Projects.Get(key);
        try
        {
            _ = new ProjectDraft(project.Key, purpose, feature);
        }
        catch (FlowException)
        {
            return BadRequest();
        }
        var path = source == "home" ? "" : "/" + source;
        if (feature is int id)
        {
            var board = await studio.Board.Handle(project, true, ct);
            if (!board.Connected || board.Feature(id) is not { } item || ProjectMembership.TagIssue(key, item) is not null)
            {
                TempData["Notice"] = "Check the team board and choose a current Feature.";
                return LocalRedirect($"/projects/{key}/features");
            }
            path += $"/{id}";
        }
        TempData[$"composer-{key}"] = purpose;
        if (feature is int selected)
        {
            TempData[$"feature-{key}"] = selected;
        }
        else
        {
            TempData.Remove($"feature-{key}");
        }

        return LocalRedirect($"/projects/{project.Key}{path}#project-draft");
    }
}
