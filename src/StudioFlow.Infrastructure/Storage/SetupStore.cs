using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;

namespace StudioFlow.Infrastructure.Storage;

internal sealed class SetupStore(LocalFiles files) : ISetupStore
{
    private string Path => files.PathFor("setup/active.json");

    public SetupSession? Current() => LocalFiles.Optional<SetupSession>(Path);

    public IDisposable Lock()
    {
        try
        {
            Directory.CreateDirectory(files.PathFor("setup"));
            return new FileStream(files.PathFor("setup/active.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        }
        catch (IOException)
        {
            throw new FlowException("Setup is already in progress. Check again in a moment.");
        }
        catch (UnauthorizedAccessException)
        {
            throw new FlowException("Check access to the local Studio Flow folder.");
        }
    }

    public void Save(SetupSession? session)
    {
        if (session is not null)
        {
            LocalFiles.Write(Path, session);
            return;
        }
        var id = Current()?.Draft?.Id;
        File.Delete(Path);
        if (id is Guid draft)
        {
            File.Delete(files.PathFor($"setup/draft-{draft:N}.json"));
        }
    }
}
