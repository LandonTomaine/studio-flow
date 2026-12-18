using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Features;
using StudioFlow.Application.Features.ReadFeature;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.CheckReadiness;

namespace StudioFlow.Application.Delivery.ShowDelivery;

public sealed record QueueOption(Ticket Item, string? Target, bool Allowed, string Message, Run? Existing)
{
    public Guid? PreviousRun { get; init; }
    public bool NeedsSetup { get; init; }
}

public sealed class ShowDelivery(IRuns runs, CheckReadiness readiness, TimeProvider clock, IProjects projects, IFeatureFiles files)
{
    public static string Status(FeatureView view, QueueOption[] options, BoardView board, bool queueEnabled = true)
    {
        if (view.Shared && !view.Changed && view.Files.Pending is null && view.VerifiedThrough == "5.4")
        {
            if (!board.Connected)
            {
                return "Shared handoff · PR check unavailable";
            }

            if (view.Files.Shared!.Deliveries.Any(r => !r.Matches(board, view.Id)))
            {
                return "Shared handoff · check the current PR";
            }
        }
        if (!view.Shared || view.Files.Pending is not null || view.Changed || view.Step.Number != "5.2")
        {
            return view.Status;
        }

        var runs = options.Select(o => o.Existing).OfType<Run>().ToArray();
        var ready = options.Count(o => o.Allowed && o.Existing is null);
        var action = queueEnabled ? "to queue" : "for Codex";
        if (runs.Length == 0)
        {
            return ready > 0 ? "Choose a ticket" : "Check ticket readiness";
        }

        if (runs.Length == 1 && ready == 0)
        {
            return runs[0].Status;
        }

        var active = runs.Where(r => !r.NeedsAttention).ToArray();
        var attention = runs.Length - active.Length;
        var watching = active.Count(r => r.Stage == Stage.Watching || r.CanCheckPrFeedback && r.CodexReport != DeliveryReport.WaitingChecks);
        var checks = active.Count(r => r.WaitingForDelivery && r.CodexReport == DeliveryReport.WaitingChecks);
        var unopened = active.Count(r => r.WaitingForDelivery && r.CodexReport == DeliveryReport.WaitingPublish);
        var working = active.Length - watching - checks - unopened;
        var parts = new List<string>();
        if (attention > 0)
        {
            parts.Add(attention == 1 ? "1 needs attention" : $"{attention} need attention");
        }

        if (ready > 0)
        {
            parts.Add($"{ready} ready {action}");
        }

        if (working > 0)
        {
            parts.Add($"{working} in delivery");
        }

        if (watching > 0)
        {
            parts.Add($"{watching} in review");
        }

        if (checks > 0)
        {
            parts.Add($"{checks} awaiting checks");
        }

        if (unopened > 0)
        {
            parts.Add(unopened == 1 ? "1 PR to open" : $"{unopened} PRs to open");
        }

        return string.Join(" · ", parts);
    }

    public async Task<QueueOption[]> Handle(Workspace project, FeatureView view, BoardView board, CancellationToken ct)
    {
        var results = new List<QueueOption>();
        var membership = new ProjectMembership(projects.List(), files);
        var existing = runs.List().Where(r => r.Project == project.Key).ToList();
        foreach (var ticket in board.Stories(view.Id))
        {
            var target = view.Files.Shared?.Stories.FirstOrDefault(s => s.Id == ticket.Id)?.Target;
            var prior = existing.LastOrDefault(r => r.Story == ticket.Id && r.Stage != Stage.Closed);
            var position = board.Connected && board.Snapshot is { } snapshot
                ? CheckPosition.Evaluate(project.Map.Scope, view.Id, ticket.Id,
                    new(snapshot.Definition, ticket, snapshot.At), clock.GetUtcNow())
                : new Eligibility(false, board.Error ?? "Position unavailable. Sync the board.");
            var reason = prior?.Status ?? (board.Snapshot is { } live ? membership.Issue(project, ticket, live.Definition, board.Feature(view.Id)) : null)
                ?? (!position.Allowed ? position.Message :
                target is null || !view.ApprovedStory(ticket.Id, target, Digest.Story(ticket))
                    ? $"Review this {ticket.Label} and its repo in Codex, then share the checkpoint." : null);
            var needsSetup = false;
            if (reason is null)
            {
                var check = await readiness.Handle(project, target!, ct);
                if (!check.Ready)
                {
                    reason = string.Join(" ", check.Missing);
                    needsSetup = true;
                }
            }
            results.Add(new(ticket, target, reason is null, reason ?? $"Ready in {target}", prior)
            {
                NeedsSetup = needsSetup,
                PreviousRun = existing.LastOrDefault(r => r.Story == ticket.Id)?.Id
            });
        }
        return results.ToArray();
    }
}
