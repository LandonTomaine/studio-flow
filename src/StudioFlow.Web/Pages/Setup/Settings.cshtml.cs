using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery.ControlRunner;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure;

namespace StudioFlow.Web.Pages;

public sealed class SettingsModel(Studio studio) : PageModel
{
    public Workspace Workspace { get; private set; } = null!;
    public BoardView Board { get; private set; } = null!;
    public bool RunnerEnabled => studio.Runner.Enabled;
    public Application.Delivery.ConfigureQueue.QueueMenu Menu { get; private set; } = null!;
    public SetupGuide Guide { get; private set; } = null!;

    public async Task OnGetAsync(string key, CancellationToken ct)
    {
        Workspace = studio.Projects.Get(key);
        ViewData["Workspace"] = Workspace;
        ViewData["Tab"] = "Settings";
        ViewData["Title"] = "Project settings";
        Board = await studio.Board.Handle(Workspace, false, ct);
        if (RunnerEnabled)
        {
            Menu = await studio.QueueDefaults.Show(ct);
        }

        Guide = await SetupGuide.Check(studio, Workspace, ct);
    }

    public IActionResult OnPostRunnerOption(string key, [FromForm] bool enabled)
    {
        _ = studio.Projects.Get(key);
        if (!ModelState.IsValid || Request.Form["enabled"].Count != 1)
        {
            return BadRequest();
        }

        try
        {
            studio.Runner.SetEnabled(enabled);
        }
        catch (FlowException e)
        {
            TempData["Notice"] = e.Message;
        }
        return LocalRedirect($"/projects/{key}/settings#queue-defaults");
    }

    public async Task<IActionResult> OnPostDefaultsAsync(string key, CancellationToken ct)
    {
        var workspace = studio.Projects.Get(key);
        if (!RunnerEnabled)
        {
            return BadRequest(ControlRunner.Disabled);
        }

        try
        {
            await studio.QueueDefaults.Save(QueueForm.Read(await Request.ReadFormAsync(ct)), ct);
            TempData["QueueSaved"] = "User defaults saved for future tickets across all projects on this computer.";
        }
        catch (FlowException e)
        {
            TempData["QueueProblem"] = e.Message;
        }
        return LocalRedirect($"/projects/{workspace.Key}/settings#queue-defaults");
    }

    public IActionResult OnGetConfig(string key)
    {
        var map = studio.Projects.Get(key).Map;
        return File(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(map, StorageOptions()), "application/json", key + ".json");
    }

    private static System.Text.Json.JsonSerializerOptions StorageOptions() =>
        new(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true, IgnoreReadOnlyProperties = true };
}
