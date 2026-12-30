using StudioFlow.Application.Projects.RefreshProject;

namespace StudioFlow.Application.Projects.FinishSetup;

public enum HookChoice { Optional, Existing, Skipped, Requested, Installed, Verified }
public sealed record Inspection(string[] Found, string? Suggested, bool HasHook = false);
public sealed record CheckReceipt(string Revision, int Fast, int? Full, string Inputs);
public sealed record RepoSetup(string Name, Inspection Inspection, string? Fast = null, int[]? Policies = null,
    DeliveryPlan? Full = null, HookChoice Hook = HookChoice.Optional, HookChoice Push = HookChoice.Optional,
    string? Workflow = null, CheckReceipt? Proof = null, string? QualityStamp = null,
    bool ExistingChecksReviewed = false, string? QualityPlan = null);

public sealed record ProjectProgress(bool Joined = false, RepoSetup[]? Repos = null, string? Reviewed = null,
    bool Saved = false, string? Blocker = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ContextPlan { get; init; }

    public bool Verified(string name) => Saved && Reviewed is not null &&
        Repos?.SingleOrDefault(r => r.Name == name)?.Proof is { Fast: > 0 } proof && proof.Inputs == Reviewed;

    public bool InventoryDone => Repos is { Length: > 0 } && (Reviewed is not null || Repos.All(r => r.ExistingChecksReviewed));
    public bool QualityPlanDone => Repos is { Length: > 0 } && (Reviewed is not null || Repos.All(r => r.QualityPlan is not null));

    public string Next()
    {
        if (Repos is not { Length: > 0 })
        {
            return "2";
        }

        if (!InventoryDone)
        {
            return "3";
        }

        if (!QualityPlanDone)
        {
            return "4";
        }

        if (Repos.Any(r => r.Fast is null))
        {
            return "5.1";
        }

        if (Repos.Any(r => r.Full is null))
        {
            return "5.2";
        }

        if (Repos.Any(r => r.Workflow is null))
        {
            return "6.1";
        }

        if (Reviewed is null)
        {
            return "6.2";
        }

        if (!Saved)
        {
            return "6.3";
        }

        return Repos.All(r => Verified(r.Name)) ? "done" : "6.4";
    }
}

public sealed record SetupStep(string Number, string Title, string Why, bool Optional = false);
public sealed record SetupGroup(string Title, string Purpose, SetupStep[] Steps);

public sealed partial record SetupStatus(Workspace Project, string Step, string Stamp, ProjectMap? Plan,
    ProjectReview? Review, string? Inputs, string? Problem, bool Locate, bool Import = false)
{
    public Quality[] Coverage { get; init; } = [];
    public static readonly SetupGroup[] Groups =
    [
        new("Register the project", "Choose the Home Repo and connect the board and code repos.",
            [new("1", "Register the project", "Register the project on this computer.")]),
        new("Context engineering", "Document how the repo works today.",
            [new("2", "Context engineering", "Review what Codex drafted to help teammates run and change the project.")]),
        new("Review existing checks", "Find what already runs in the repo or in CI.",
            [new("3", "Review existing checks", "Trace each repo’s scripts, tests and CI to the rules they enforce. Confirm any gaps.")]),
        new("Choose what to add", "Keep, add, defer or skip checks that make sense for this repo.",
            [new("4", "Choose improvements", "Review the biggest risks first. Agree what to keep, add, defer or skip."),
             new("4.1", "Hooks", "Choose whether Codex should check for a fast test result before handoff.", Optional: true)]),
        new("Agree on fast and full checks", "Choose the commands after deciding what coverage to add.",
            [new("5.1", "Fast checks", "Fast checks catch mistakes before you open a PR. With your permission, Codex can show what fails in an isolated copy."),
             new("5.2", "Full checks", "Use required PR checks or an agreed full local suite.")]),
        new("Review, apply and verify", "Review the files, approve changes, save and verify.",
            [new("6.1", "Define ticket delivery", "Agree what Codex should do on one ticket and what evidence to show."),
             new("6.2", "Review and apply", "Review exact file changes in Codex before anyone edits the repos."),
             new("6.3", "Apply project settings", "Save the reviewed folders and commands on this computer."),
             new("6.4", "Test the setup", "Run the agreed checks so a queued ticket can use them.")])
    ];

    public bool Complete => Step == "done";
    public string Title => Complete ? "Studio Flow is updated" : Groups.SelectMany(g => g.Steps).Single(s => s.Number == Step).Title;
    public string MapFile => $"studioflow/projects/{Project.Key}.json";
    public bool CanSave => (Step == "6.3" || Locate) && Review is not null && Problem is null;
}

public sealed record CompletionPlan(string File, string Contents, string Stamp, bool Exists);

public interface IRepoChecks
{
    Quality Coverage(string folder, RepoSetup repo);
    CompletionPlan PreviewCompletion();
    void InstallCompletion(string stamp);
    Task<Inspection> Inspect(string folder, CancellationToken ct);
    string Instructions(string folder, string relative);
    Task InstallPush(string folder, string map, Target target, string? fix, CancellationToken ct);
    Task<CheckReceipt> Verify(string folder, Target target, string inputs, CancellationToken ct);
}

public interface IBuildPolicies
{
    Task<int[]> Required(Scope scope, Target target, CancellationToken ct);
}
