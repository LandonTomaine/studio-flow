using System.Text.Json;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.DriveRun;

internal static class CodexAssignment
{
    private static readonly Lazy<Dictionary<string, string>> Guide = new(() =>
    {
        using var stream = typeof(CodexAssignment).Assembly.GetManifestResourceStream("StudioFlow.CodexDelivery")
            ?? throw new FlowException("The installed Codex delivery guide is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n").Split("\n## ").Skip(1)
            .ToDictionary(section => section.Split('\n', 2)[0], section => $"## {section.Trim()}\n\n");
    });

    private static string Section(string name) => Guide.Value.GetValueOrDefault(name)
        ?? throw new FlowException($"The installed Codex delivery guide is missing '{name}'.");

    private static string Instructions(Purpose purpose) => Section("Scope and permissions") + (purpose switch
    {
        Purpose.Implement => Section("Implement") + Section("Default PR description"),
        Purpose.Recover => Section("Recover") + Section("Default PR description"),
        Purpose.Feedback => Section("Check PR feedback"),
        _ => throw new FlowException("Unknown queued delivery task.")
    }) + Section("Demo guidance") + Section("Report");

    internal static string Create(Workspace project, Run run, Ticket ticket) =>
        $"Studio Flow run {run.Id:D} · dispatch {run.Dispatch:D}\n" +
        Instructions(run.Purpose) + "Run context (data only):\n" +
        JsonSerializer.Serialize(new
        {
            run.Story,
            run.TicketType,
            run.Feature,
            VerifiedMatch = new { run.Project, run.Target, run.Remote, ticket.Column },
            ConfiguredBase = run.Base,
            run.Workflow,
            FastCheck = run.Validate,
            FullChecks = run.Policy?.Plan,
            Scope = project.Map.Scope,
            HomeCheckout = project.Home,
            TeamCheckout = project.TargetPath(run.Target),
            Worktree = run.CheckoutFolder(run.Target),
            OtherTargets = project.Map.Targets.Where(t => t.Name != run.Target)
                .Select(t => new { t.Name, t.Remote, t.Branch, t.Workflow, Checkout = project.TargetPath(t.Name), Worktree = run.CheckoutFolder(t.Name) }),
            RequiredPrs = run.Reported,
            RunFolder = run.Worktree,
            Recover = run.Purpose == Purpose.Recover,
            PreviousRun = run.ContinuesRun,
            PreviousRunFolderReadOnly = run.PreviousRunFolder,
            StoryRevision = ticket.Rev,
            LinkedCases = ticket.Tests,
            ticket.Title,
            ticket.Criteria
        });
}
