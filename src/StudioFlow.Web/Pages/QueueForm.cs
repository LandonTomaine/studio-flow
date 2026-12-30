using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.ConfigureQueue;
using StudioFlow.Application.Projects;

namespace StudioFlow.Web.Pages;

public sealed record QueueForm(QueueMenu Menu, string Key, int? Story = null)
{
    public string Id => Story?.ToString() ?? "default";
    private static string Required(IFormCollection form, string key)
    {
        if (form[key].Count != 1 || form[key][0] is not { Length: > 0 } value)
        {
            throw new FlowException("Queue settings are incomplete. Review your choices before continuing.");
        }

        return value;
    }

    public static QueueSettings Read(IFormCollection form) =>
        new(Required(form, "model"), Required(form, "effort"), Required(form, "reviewer") switch
        {
            "user" => Reviewer.User,
            "auto" => Reviewer.AutoReview,
            _ => throw new FlowException("Choose a supported reviewer.")
        });

    // A default submission describes what was displayed. Only an explicit edit supplies an override.
    public static (QueueSettings? Ticket, QueueSettings? ExpectedDefaults) ReadTicket(IFormCollection form) =>
        Required(form, "choiceSource") switch
        {
            "defaults" => (null, Read(form)),
            "ticket" => (Read(form), null),
            _ => throw new FlowException("Refresh the ticket and review your queue settings.")
        };

    public static string Review(Reviewer? reviewer) => reviewer switch
    {
        Reviewer.AutoReview => "Auto-review",
        Reviewer.User => "Manual review",
        _ => "User default"
    };

    public static string Reasoning(string? level) => level switch
    {
        null => "User default",
        "xhigh" => "Extra high",
        _ => char.ToUpperInvariant(level[0]) + level[1..]
    };
}
