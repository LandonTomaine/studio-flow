using Registration = StudioFlow.Application.Projects.RegisterProject.RegisterProject;

namespace StudioFlow.Application.Projects;

// Prepare a scoped skill invocation. No desktop launch or turn submission.
public sealed class ProjectDraft
{
    public string Project { get; }
    public string Action { get; }
    public string Prompt { get; }
    public int? Feature { get; }

    public ProjectDraft(string key, string action, int? feature = null)
    {
        Project = Registration.ValidKey(key);
        Action = action;
        Feature = feature;
        var command = action switch
        {
            "new-feature" or "ticket" when feature is null => $"$workflow {action}",
            "workflow" when feature is > 0 => $"$workflow feature {feature}",
            "setup-story" when feature is null => "$finish-setup setup-story",
            "finish-setup" when feature is null => "$finish-setup",
            _ => throw new FlowException("Choose a project action.")
        };
        Prompt = $"{command} project '{Project}'";
    }
}
