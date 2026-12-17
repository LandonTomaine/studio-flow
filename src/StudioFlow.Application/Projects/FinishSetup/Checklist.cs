namespace StudioFlow.Application.Projects.FinishSetup;

public sealed record SetupItem(SetupStep Step, string Status, bool Done);

public sealed partial record SetupStatus
{
    // The site and Codex read the same decisions. A later step is never evidence for an earlier one.
    public SetupItem[] Checklist()
    {
        var progress = Project.Setup;
        var repos = Import || Locate ? [] : progress?.Repos ?? [];
        var total = Project.Map.Targets.Length;
        var reviewed = !Import && !Locate && Inputs is not null && progress?.Reviewed == Inputs;
        var saved = reviewed && progress!.Saved;

        SetupItem Item(SetupStep step)
        {
            if (step.Optional)
            {
                var choices = repos.SelectMany(r => new[] { r.Hook, r.Push })
                    .Where(c => c != HookChoice.Optional).Distinct().ToArray();
                return choices switch
                {
                    [] => new(step, "Not chosen", false),
                    [var only] when repos.All(r => r.Hook == only) => new(step, only.ToString(), only == HookChoice.Verified),
                    [var only] when repos.All(r => r.Push == only && r.Hook == HookChoice.Optional) =>
                        new(step, $"Git · {only}", only == HookChoice.Verified),
                    _ => new(step, "Mixed", false)
                };
            }

            int count = step.Number switch
            {
                "1" => !Import && !Locate ? total : 0,
                "2" => repos.Length,
                "3" => progress?.Reviewed is not null && !Locate && !Import ? repos.Length : repos.Count(r => r.ExistingChecksReviewed),
                "4" => progress?.Reviewed is not null && !Locate && !Import ? repos.Length : repos.Count(r => r.QualityPlan is not null),
                "5.1" => repos.Count(r => r.Fast is not null),
                "5.2" => repos.Count(r => r.Full is not null),
                "6.1" => repos.Count(r => r.Workflow is not null),
                "6.2" => reviewed ? total : 0,
                "6.3" => saved ? total : 0,
                "6.4" when saved => repos.Count(r => progress!.Verified(r.Name)),
                _ => 0
            };
            bool done = total > 0 && count == total;
            var label = done ? "Done" : Step == step.Number && Problem is not null ? "Blocked"
                : count > 0 ? $"{count} of {total}" : Step == step.Number ? "Current" : "Not done";
            return new(step, label, done);
        }

        return Groups.SelectMany(g => g.Steps).Select(Item).ToArray();
    }
}
