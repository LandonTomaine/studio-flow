using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure;

namespace StudioFlow.Web.Pages;

public sealed record SetupGuide(Workspace Project, IReadOnlyDictionary<string, Readiness> Targets)
{
    public bool Ready => Targets.Values.All(t => t.Ready);
    public static string Iteration(string value) => value switch { "*" => "All iterations", "@current" => "Current sprint", _ => value };
    public static string RepoName(string remote) => Uri.UnescapeDataString(remote.TrimEnd('/').Split('/').Last());

    // Finish setup can resume in a new chat. Identify only this local registration and the site serving it.
    public static string Prompt(Studio studio, ProjectDraft draft, int? port) =>
        draft.Action is "finish-setup" or "setup-story"
            ? $"{draft.Prompt} \"{studio.Files.PathFor($"projects/{draft.Project}.json")}\" http://127.0.0.1:{port}"
            : draft.Prompt;

    public static async Task<SetupGuide> Check(Studio studio, Workspace project, CancellationToken ct)
    {
        var targets = new Dictionary<string, Readiness>();
        foreach (var target in project.Map.Targets)
        {
            targets.Add(target.Name, await studio.Readiness.Handle(project, target.Name, ct));
        }

        return new(project, targets);
    }
}
