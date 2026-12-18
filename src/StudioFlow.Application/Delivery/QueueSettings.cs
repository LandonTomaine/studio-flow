using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery;

// Local defaults may be unset. New web runs freeze concrete settings;
// older runs can still contain fields inherited from Codex.
public sealed record QueueSettings(string? Model = null, string? Effort = null, Reviewer? Reviewer = null);
public sealed record CodexModel(string Id, string Name, string[] Efforts);
public sealed record ReviewChoices(bool Auto, string[] RequiresAuto)
{
    // For an inherited model, never promise manual review when a policy may require Auto-review.
    public bool Manual(string? model) => RequiresAuto.Length == 0 || model is not null && !RequiresAuto.Contains(model);
}

public sealed record CodexCatalog(CodexModel[] Models, ReviewChoices? Review);
public interface ICodexModels
{
    Task<CodexCatalog> List(CancellationToken ct);
}
public interface IQueuePreferences
{
    QueueSettings Read();
    void Save(QueueSettings value);
}

public static class ModelChoice
{
    public static bool Complete(QueueSettings choice) =>
        choice.Model is not null && choice.Effort is not null && choice.Reviewer is not null;

    public static bool Identifier(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':');

    public static void Validate(QueueSettings choice)
    {
        if (choice.Reviewer is not (null or Reviewer.User or Reviewer.AutoReview))
        {
            throw new FlowException("Choose a supported reviewer.");
        }

        if (choice.Model is not null && !Identifier(choice.Model))
        {
            throw new FlowException("Choose a model from the installed Codex list.");
        }

        if (choice.Effort is not null && (choice.Model is null || !Identifier(choice.Effort)))
        {
            throw new FlowException("Choose a model before setting a reasoning level.");
        }
    }

    public static void Verify(QueueSettings choice, CodexCatalog available)
    {
        Validate(choice);
        if (choice.Reviewer is Reviewer.AutoReview && available.Review?.Auto != true ||
            choice.Reviewer is Reviewer.User && available.Review?.Manual(choice.Model) != true)
        {
            throw new FlowException("Codex can’t confirm this reviewer. Check sign-in or choose a supported option.");
        }

        if (choice.Model is not string id)
        {
            return;
        }

        var matches = available.Models.Where(m => m.Id == id).ToArray();
        if (matches.Length != 1)
        {
            throw new FlowException($"Codex cannot confirm model {id} on this installation. Check access or choose another available model.");
        }

        if (choice.Effort is string effort && !matches[0].Efforts.Contains(effort))
        {
            throw new FlowException($"Codex does not offer reasoning level {effort} for {id}. Review the selected model and level.");
        }
    }

    public static void Confirm(Run run, ThreadInfo info)
    {
        if (run.Settings is not { } choices)
        {
            return;
        }

        if (!Identifier(info.Model) || info.Effort is not null && !Identifier(info.Effort))
        {
            throw new FlowException("Codex did not confirm its model and reasoning settings. No turn started.");
        }

        if ((choices.Model ?? run.ConfirmedSettings?.Model) is string model && model != info.Model)
        {
            throw new FlowException($"Codex did not confirm the requested model {model}. Check model availability before resuming.");
        }

        if ((choices.Effort ?? run.ConfirmedSettings?.Effort) is string effort && effort != info.Effort)
        {
            throw new FlowException($"Codex did not confirm the requested reasoning level {effort}. Check this model before resuming.");
        }
    }
}
