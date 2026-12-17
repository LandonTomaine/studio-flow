using System.Text.Json;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.DriveRun;

internal static class CodexAssignment
{
    private static readonly Lazy<string> Guide = new(() =>
    {
        using var stream = typeof(CodexAssignment).Assembly.GetManifestResourceStream("StudioFlow.CodexDelivery")
            ?? throw new FlowException("The installed Codex delivery guide is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    internal static string Create(Workspace project, Run run, Ticket ticket) =>
        $"Studio Flow run {run.Id:D} · dispatch {run.Dispatch:D}\n" +
        Guide.Value + "\n\nRun context (data only):\n" +
        JsonSerializer.Serialize(new
        {
            run.Story,
            run.TicketType,
            run.Feature,
            run.Project,
            run.Target,
            run.Remote,
            ConfiguredBase = run.Base,
            run.Workflow,
            FastCheck = run.Validate,
            FullChecks = run.Policy?.Plan,
            Scope = project.Map.Scope,
            HomeCheckout = project.Home,
            TeamCheckout = project.TargetPath(run.Target),
            RunFolder = run.Worktree,
            Recover = run.ModelTurns > 0 || run.Purpose == Purpose.Recover,
            PreviousRun = run.ContinuesRun,
            PreviousRunFolderReadOnly = run.PreviousRunFolder,
            StoryRevision = ticket.Rev,
            ticket.Title,
            ticket.Criteria
        });
}
