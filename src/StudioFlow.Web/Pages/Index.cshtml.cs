using Microsoft.AspNetCore.Mvc.RazorPages;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure;

namespace StudioFlow.Web.Pages;

public sealed class IndexModel(Studio studio) : PageModel
{
    public IReadOnlyList<Workspace> Projects => studio.Projects.List();
}
