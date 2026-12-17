namespace StudioFlow.Application.Features;

public sealed record Step(string Number, string Title);
public sealed record Phase(int Number, string Title, string Purpose, Step[] Steps);

public static class Workflow
{
    public static readonly Phase[] Phases = [
        new(1, "Intake", "Gather the request and establish the Azure DevOps Feature.", [
            new("1.1", "Collect source material"), new("1.2", "Prepare context for Codex"),
            new("1.3", "Azure DevOps Feature")]),
        new(2, "Product decisions", "Agree on behavior, exceptions and scope.", [
            new("2.1", "Review scope and edge cases"), new("2.2", "Confirm expected behavior"),
            new("2.3", "Publish the agreed scope")]),
        new(3, "Technical design", "Choose how to build the approved behavior.", [
            new("3.1", "Choose an implementation"), new("3.2", "Record technical decisions")]),
        new(4, "Refinement", "Define small tickets with acceptance criteria.", [
            new("4.1", "Draft tickets and acceptance criteria"), new("4.2", "Link reviewed tickets")]),
        new(5, "Delivery", "Work on tickets, verify changes and hand off the PRs.", [
            new("5.1", "Review Test Plans coverage"), new("5.2", "Implement tickets"),
            new("5.3", "Validate code and review fixes"), new("5.4", "Hand off pull requests")])
    ];

    public static readonly Step[] Steps = Phases.SelectMany(p => p.Steps).ToArray();
    public static int Index(string number) => Array.FindIndex(Steps, s => s.Number == number) is var i && i >= 0
        ? i : throw new Projects.FlowException("Unknown step. Choose a number from 1.1 through 5.4.");
    public static bool Reached(string? through, string number) => through is not null && Index(through) >= Index(number);
    public static Step Current(string? through) => Steps[through is null ? 0 : Math.Min(Index(through) + 1, Steps.Length - 1)];
    public const string StoryDraft = "story.md";
    public static readonly Dictionary<string, string> Required = new()
    {
        ["PRD.md"] = "2.3",
        ["TDD.md"] = "3.2"
    };
}
