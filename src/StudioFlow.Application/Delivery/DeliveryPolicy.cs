using StudioFlow.Application.Boards;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery;

public sealed record DeliveryPolicy(DeliveryPlan Plan, Scope Scope, Guid Board, string Field, string InitialColumn)
{
    public bool Matches(BoardDefinition board) => Board == board.Id && Field == board.Field;
}

// The grant is for one tested revision and the previously observed remote tip.
// A missing dispatch means the runner has not yet authorized publication.
public sealed record Publication(string Revision, string? Previous, Guid? Dispatch = null)
{
    // Null on a pre-upgrade dispatch. New scoped commands must consume their grant.
    public bool? Claimed { get; init; }
    public bool AccessDenied { get; init; }
}
// The PR can also be checked from a shared receipt without a local runner session.
public sealed record ReviewTarget(string Remote, string Branch, string Base, int Story, int Number,
    string? Revision, DeliveryPlan? Plan, Guid? RunId = null)
{
    public bool CurrentDemo { get; init; }

    public static ReviewTarget From(Run run) => new(run.Remote, run.Branch, run.Base, run.Story,
        run.Pr?.Number ?? throw new FlowException("PR not recorded."), run.Pr.Revision, run.Policy?.Plan, run.Id);
}

public enum CheckState { Missing, Stale, Pending, Failed, Passed, Blocked }
public sealed record BuildCheck(int Definition, int Build, int Attempt, string? Revision, CheckState State)
{
    public string Key => $"ci/{Revision}/{Definition}/{Build}/{Attempt}";
}

public sealed record PrChecks(string Revision, bool Linked, bool Reviewed, string? Demo, BuildCheck[] Builds)
{
    public bool Complete(DeliveryPlan plan) =>
        Linked && Reviewed && ValidLink(Demo) && Builds.Length == plan.Definitions().Length &&
        plan.Definitions().All(id => Builds.Count(b => b.Definition == id && b.State == CheckState.Passed &&
            b.Revision == Revision && b.Build > 0 && b.Attempt > 0) == 1);

    public static bool ValidLink(string? link) =>
        link is { Length: > 0 and <= 1024 } && Uri.TryCreate(link, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.IsDefaultPort &&
        !link.Any(char.IsWhiteSpace) && !link.Any(char.IsControl) && uri.AbsolutePath.Length > 1;
}

public enum Blocker { Access, Validation, Publication, Review, Evidence, Pipeline, Environment }
public enum BoardAction { Advance, Comment }
public sealed record BoardIntent(BoardAction Action, int Revision, string Key, string? Source);
public sealed record Handoff(string Revision, string Column, int StoryRev, DateTimeOffset At);
