using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;
using StudioFlow.Infrastructure;

namespace StudioFlow.Web.Pages;

public sealed class SetupModel(Studio studio) : PageModel
{
    public SetupResult Setup { get; private set; } = new(SetupState.Unavailable);

    public async Task OnGetAsync(CancellationToken ct)
    {
        try
        {
            Setup = await studio.Bootstrap.Handle(SetupAction.Check, ct);
        }
        catch (FlowException)
        {
            Setup = new(SetupState.WrongSession);
        }
    }

    public Task<IActionResult> OnPostInstallAsync(CancellationToken ct) => RequestAction(SetupAction.Install, ct);
    public Task<IActionResult> OnPostOpenCodexAsync(CancellationToken ct) => RequestAction(SetupAction.OpenCodex, ct);
    public Task<IActionResult> OnPostStartAsync(CancellationToken ct) => RequestAction(SetupAction.Start, ct);
    public Task<IActionResult> OnPostRetryAsync(Guid retryId, CancellationToken ct) => RequestAction(SetupAction.Retry, ct, retryId);
    public Task<IActionResult> OnPostResumeAsync(CancellationToken ct) => RequestAction(SetupAction.Resume, ct);

    private async Task<IActionResult> RequestAction(SetupAction action, CancellationToken ct, Guid? retryId = null)
    {
        try
        {
            TempData["Notice"] = (await studio.Bootstrap.Handle(action, ct, retryId)).Notice;
        }
        catch (FlowException ex)
        {
            TempData["Notice"] = ex.Message;
        }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRegisterAsync(Guid reviewId, CancellationToken ct)
    {
        try
        {
            var saved = await studio.Bootstrap.Register(reviewId, ct);
            return LocalRedirect($"/projects/{saved.Key}/setup");
        }
        catch (FlowException ex)
        {
            TempData["Notice"] = ex.Message;
            return RedirectToPage();
        }
    }
}
