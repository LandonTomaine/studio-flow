using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.RegisterProject;

namespace StudioFlow.Infrastructure.Storage;

public sealed class ProjectFiles(LocalFiles files) : IProjects
{
    private string Location(string key) => files.PathFor($"projects/{RegisterProject.ValidKey(key)}.json");

    public IReadOnlyList<Workspace> List()
    {
        var folder = files.PathFor("projects");
        if (!Directory.Exists(folder))
        {
            return [];
        }

        return Directory.EnumerateFiles(folder, "*.json").Select(path => Get(Path.GetFileNameWithoutExtension(path)))
            .OrderBy(p => p.Map.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public Workspace Get(string key)
    {
        var path = Location(key);
        if (!File.Exists(path))
        {
            throw new FlowException("This project has not been registered here.");
        }

        var project = LocalFiles.Read<Workspace>(path);
        RegisterProject.CheckMap(project.Map);
        if (project.Key != key)
        {
            throw new FlowException("The registration key has changed.");
        }

        return project;
    }

    public ProjectMap Shared(string path, string key) =>
        LocalFiles.Read<ProjectMap>(LocalFiles.Under(path, $"studioflow/projects/{RegisterProject.ValidKey(key)}.json"));

    public void Update(Workspace expected, Workspace workspace)
    {
        using var lease = Lock(workspace.Key);
        var previous = Get(workspace.Key);
        if (System.Text.Json.JsonSerializer.Serialize(previous, LocalFiles.Json) !=
            System.Text.Json.JsonSerializer.Serialize(expected, LocalFiles.Json))
        {
            throw new FlowException("Setup changed in another window. Check the current step again.");
        }

        if (previous.Home != workspace.Home || previous.Map.HomeRemote != workspace.Map.HomeRemote)
        {
            throw new FlowException("The local Home Repo changed. Review this registration again.");
        }

        LocalFiles.Write(Location(workspace.Key), workspace);
    }

    private FileStream Lock(string key)
    {
        try
        {
            return new FileStream(files.PathFor($"projects/{RegisterProject.ValidKey(key)}.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FlowException("Setup is busy or read-only. Check local access and try again.");
        }
    }

    public void Save(Workspace workspace) => LocalFiles.Write(Location(workspace.Key), workspace, false);
}
