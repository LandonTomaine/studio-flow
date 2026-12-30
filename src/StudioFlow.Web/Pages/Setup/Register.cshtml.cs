using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure;

namespace StudioFlow.Web.Pages;

public sealed class RegisterModel(Studio studio) : PageModel
{
    [BindProperty(SupportsGet = true)] public bool Join { get; set; }
    [BindProperty] public Registration Form { get; set; } = new();

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        try
        {
            if (!ModelState.IsValid)
            {
                throw new FlowException("Check the fields and try again.");
            }

            var project = Join
                ? await studio.Register.Join(Form.Home, Form.Key, Form.JoinPaths(), ct)
                : await studio.Register.Handle(Form.Create(), ct);
            return LocalRedirect($"/projects/{project.Key}/setup");
        }
        catch (FlowException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }
    }
}

public sealed class Registration
{
    public string Key { get; set; } = "";
    public string Home { get; set; } = "";
    public string? OtherPaths { get; set; }
    public string? Name { get; set; }
    public string? Remote { get; set; }
    public string? Trunk { get; set; } = "main";
    public string? Org { get; set; }
    public string? Project { get; set; }
    public string? Team { get; set; }
    public string? Area { get; set; }
    public bool RequireProjectTag { get; set; }
    public string? Iteration { get; set; } = "@current";
    public string? Tenant { get; set; }
    public string? SignOff { get; set; }
    public List<TargetInput> Targets { get; set; } = [new()];

    public Dictionary<string, string> JoinPaths()
    {
        var paths = new Dictionary<string, string>();
        foreach (var line in (OtherPaths ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Split('=', 2) is not [var key, var value] || !paths.TryAdd(key, value))
            {
                throw new FlowException("Use one code repo per line, with its key, an equals sign and the full folder path.");
            }
        }
        return paths;
    }

    public Workspace Create()
    {
        if (!Guid.TryParse(Tenant, out var tenant))
        {
            throw new FlowException("Enter an Entra tenant GUID.");
        }

        if (!string.IsNullOrWhiteSpace(SignOff) && !Guid.TryParse(SignOff, out _))
        {
            throw new FlowException("Enter the board column GUID or leave it blank.");
        }

        var scope = new Scope(Org ?? "", Project ?? "", Team ?? "", "Stories", Area ?? "", Iteration ?? "",
            tenant, string.IsNullOrWhiteSpace(SignOff) ? null : Guid.Parse(SignOff))
        { RequireProjectTag = RequireProjectTag };
        var targets = Targets.Select(t => new Target(t.Key ?? "", t.Remote ?? Remote ?? "", t.Branch ?? Trunk ?? "",
            t.Workflow ?? "", t.Command ?? "", t.Builds is null && t.Full is null ? null : new(t.Builds, t.Full))).ToArray();
        if (targets.Select(t => t.Name).Distinct().Count() != targets.Length)
        {
            throw new FlowException("Use distinct target keys.");
        }

        var config = new ProjectMap(1, Key, Name ?? "", Remote ?? "", Trunk ?? "", scope, targets);
        return new(config, Home, Targets.ToDictionary(t => t.Key ?? "", t => t.Path ?? (t.Remote is null || t.Remote == Remote ? Home : "")));
    }
}

public sealed class TargetInput
{
    public string? Key { get; set; } = "app";
    public string? Remote { get; set; }
    public string? Path { get; set; }
    public string? Branch { get; set; }
    public string? Workflow { get; set; } = "studioflow/workflow.md";
    public string? Command { get; set; }
    public string? Builds { get; set; }
    public string? Full { get; set; }
}
