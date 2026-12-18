using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.ConfigureQueue;

public sealed record QueueMenu(QueueSettings Defaults, CodexCatalog Catalog, string? Problem)
{
    public CodexModel[] Models => Catalog.Models;
    public bool CanChoose => Catalog.Review is { } review &&
        Models.Any(model => model.Efforts.Length > 0 && (review.Auto || review.Manual(model.Id)));
    public bool HasDefaults => Problem is null && ModelChoice.Complete(Defaults);

    // A suggestion for the form only. Never turn a missing or unreadable preference into consent.
    public Reviewer? SelectedReviewer => Defaults.Reviewer ??
        (Problem is null && Catalog.Review?.Auto == true ? Reviewer.AutoReview : null);
}

public sealed class ConfigureQueue(IQueuePreferences preferences, ICodexModels models, TimeProvider clock, bool userDefaultsOnly = false)
{
    private sealed record Display(CodexCatalog Models, DateTimeOffset Expires);
    private volatile Display? display;

    public async Task<QueueMenu> Show(CancellationToken ct, bool liveUpdate = false)
    {
        QueueSettings current = new();
        string? problem = null;
        try
        {
            var saved = preferences.Read();
            ModelChoice.Validate(saved);
            current = saved;
        }
        catch (FlowException)
        {
            // Local queue preferences must never prevent supervised work.
            problem = "Can’t read user defaults. Review and save your choices in Project settings.";
        }

        CodexCatalog available = new([], null);
        try
        {
            // Only background refreshes can reuse a display. Reload, save and queue read fresh capabilities.
            available = liveUpdate && display is { } shown && shown.Expires > clock.GetUtcNow()
                ? shown.Models : await Refresh(ct);
            ModelChoice.Verify(current, available);
            return new(current, available, problem);
        }
        catch (FlowException e)
        {
            return new(current, available, e.Message);
        }
    }

    public async Task<QueueSettings> Resolve(QueueSettings? ticket, CancellationToken ct, QueueSettings? expectedDefaults = null)
    {
        // A complete override stands alone, including when the saved model is no longer available.
        if (expectedDefaults is null && ticket is not null && ModelChoice.Complete(ticket))
        {
            return await Verify(ticket, ct);
        }

        var saved = preferences.Read();
        if (expectedDefaults is not null && (ticket is not null || saved != expectedDefaults))
        {
            throw DefaultsChanged();
        }

        var choice = ticket ?? saved;
        if (userDefaultsOnly && ticket is not null)
        {
            choice = new(ticket.Model ?? saved.Model, ticket.Effort ?? (ticket.Model is null || ticket.Model == saved.Model ? saved.Effort : null),
                ticket.Reviewer ?? saved.Reviewer);
        }

        var verified = await Verify(choice, ct);
        if (expectedDefaults is not null && preferences.Read() != expectedDefaults)
        {
            throw DefaultsChanged();
        }

        return verified;

        static FlowException DefaultsChanged() => new("User defaults changed. Review the updated settings before queueing.");
    }

    private async Task<CodexCatalog> Refresh(CancellationToken ct)
    {
        display = null;
        var catalog = await models.List(ct);
        display = new(catalog, clock.GetUtcNow().AddMinutes(1));
        return catalog;
    }

    private async Task<QueueSettings> Verify(QueueSettings choice, CancellationToken ct)
    {
        ModelChoice.Validate(choice);
        if (userDefaultsOnly && !ModelChoice.Complete(choice))
        {
            throw new FlowException("Save user defaults in Project settings or choose a model, reasoning level and reviewer for this ticket.");
        }

        if (choice.Model is not null || choice.Reviewer is not null)
        {
            ModelChoice.Verify(choice, await Refresh(ct));
        }

        return choice;
    }

    public async Task Save(QueueSettings settings, CancellationToken ct) =>
        preferences.Save(await Verify(settings, ct));
}
