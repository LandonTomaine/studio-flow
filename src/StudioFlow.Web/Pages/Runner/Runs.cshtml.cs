using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.ControlRunner;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Web.Pages;

public sealed class RunsModel(Studio studio) : PageModel
{
    public bool RunnerEnabled => studio.Runner.Enabled;
    public bool RunnerCanQueue => studio.Runner.CanQueue;
    public Workspace Workspace { get; private set; } = null!;
    public Run[] Runs { get; private set; } = [];
    public Run? Current { get; private set; }
    public Guid? ActiveRun { get; private set; }
    public string Status(Run run) => run.Stage == Stage.Driving && !run.Held && !run.AwaitingPermission &&
        !run.ReviewerLocked && ActiveRun != run.Id ? "Runner status unknown" :
        run.Status;
    public ReportedPullRequest? ReviewLink { get; private set; }
    public static PrChecks? ChecksFor(Run run) =>
        run.Pr is not null && run.TestedHead && run.Checks?.Revision == run.Head ? run.Checks : null;

    public void OnGet(string key, Guid? runId)
    {
        Workspace = studio.Projects.Get(key);
        ActiveRun = studio.Runner.Status().Active;
        ViewData["Workspace"] = Workspace;
        ViewData["RunId"] = runId;
        ViewData["Title"] = ViewData["Tab"] = "Runs";
        Runs = studio.Runs.List().Where(r => r.Project == key)
            .OrderBy(r => r.HoldsSlot || !r.Held && r.InFlight ? 0 : !r.Held && r.Stage == Stage.Queued ? 1 : 2)
            .ThenBy(r => r.Stage == Stage.Queued && !r.Held ? r.Sequence : -r.Sequence)
            .ThenByDescending(r => r.Created).ToArray();
        if (runId is not null)
        {
            Current = Runs.SingleOrDefault(r => r.Id == runId) ?? throw new FlowException("Run not found in this project.");
        }

        ReviewLink = ReportedPullRequest.Read(studio.Files, Workspace, Current);
    }

    public IActionResult OnGetRunner([FromRoute] string key, [FromRoute] Guid? runId)
    {
        _ = studio.Projects.Get(key);
        return RunnerEnabled ? Partial("_RunnerBar", (key, runId)) : new NoContentResult();
    }

    public IActionResult OnPostRunner([FromRoute] string key, [FromForm] string command, [FromForm] Guid? version)
    {
        _ = studio.Projects.Get(key);
        if (!ModelState.IsValid || !version.HasValue || Request.Form["command"].Count != 1 ||
            Request.Form["version"].Count != 1 || command is not ("start" or "pause" or "resume" or "drain" or "stop"))
        {
            return BadRequest("Choose a current runner action.");
        }

        if (!RunnerEnabled && command is "start" or "resume")
        {
            return BadRequest(ControlRunner.Disabled);
        }

        var inline = Request.Headers.ContainsKey("X-StudioFlow-Live");
        try
        {
            studio.Runner.Request(command, version.Value);
        }
        catch (FlowException e)
        {
            if (inline)
            {
                return BadRequest(e.Message);
            }

            TempData["Notice"] = e.Message;
        }
        if (inline)
        {
            return new NoContentResult();
        }
        // An early click can submit before the live module loads. Return only to this project.
        var home = $"/projects/{key}";
        if (Uri.TryCreate(Request.Headers.Referer, UriKind.Absolute, out var from) &&
            from.Scheme == Request.Scheme && from.Authority == Request.Host.Value &&
            (from.AbsolutePath == home || from.AbsolutePath.StartsWith(home + "/", StringComparison.Ordinal)))
        {
            return LocalRedirect(from.PathAndQuery);
        }

        return LocalRedirect($"{home}/runs");
    }

    public async Task<IActionResult> OnPostAsync(string key, Guid runId, string command, CancellationToken ct)
    {
        var run = studio.Runs.Get(runId);
        if (run.Project != key)
        {
            throw new FlowException("The run belongs to another project.");
        }

        try
        {
            if (command != "open" && studio.Runs.List().Any(r => r.ContinuesRun == runId))
            {
                throw new FlowException("This ticket already continued in a new chat.");
            }

            switch (command)
            {
                case "continue-in-new-chat":
                    if (!RunnerEnabled || !studio.Runner.CanQueue)
                    {
                        throw new FlowException(ControlRunner.StartFirst);
                    }

                    if (Request.Form["finished"].Count != 1 || Request.Form["finished"] != "yes")
                    {
                        throw new FlowException("Confirm that you’ve finished working in Codex.");
                    }

                    var next = await studio.Control.ContinueInNewChat(studio.Projects.Get(key), runId, ct);
                    return LocalRedirect($"/projects/{key}/runs/{next.Id:D}");
                case "release":
                    studio.Control.Release(runId, Request.Form["finished"].Count == 1 && Request.Form["finished"] == "yes");
                    break;
                case "retry-model":
                    if (!RunnerEnabled)
                    {
                        throw new FlowException(ControlRunner.Disabled);
                    }

                    studio.Control.ReturnRejectedModelToQueueOptions(runId);
                    return LocalRedirect(run.Feature is int feature
                        ? $"/projects/{key}/features/{feature}#story-{run.Story}"
                        : $"/projects/{key}/tickets#item-{run.Story}");
                case "open":
                    studio.Control.Open(runId);
                    break;
                case "takeover":
                    studio.Control.Suspend(runId, Hold.TakenOver);
                    break;
                case "pause":
                    studio.Control.Suspend(runId, Hold.Paused);
                    break;
                case "stop":
                    studio.Control.Suspend(runId, Hold.Stopped);
                    break;
                case "check-reviewer":
                    studio.Control.CheckReviewer(runId);
                    break;
                case "check-update":
                    await studio.Reviews.CheckUpdate(runId, ct);
                    break;
                case "confirm-stop":
                    studio.Control.ConfirmStopped(runId);
                    break;
                case "resume":
                    if (!RunnerEnabled)
                    {
                        throw new FlowException(ControlRunner.Disabled);
                    }

                    await studio.Control.Resume(studio.Projects.Get(key), runId, ct);
                    break;
                default:
                    throw new FlowException("Unknown run action.");
            }
        }
        catch (FlowException ex)
        {
            TempData["Notice"] = ex.Message;
        }
        return LocalRedirect($"/projects/{key}/runs/{runId:D}");
    }
}
