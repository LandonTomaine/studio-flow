using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Features.SelectCases;

public sealed class SelectCases(IFeatureFiles files)
{
    public void Handle(Workspace project, int id, string[] fingerprints)
    {
        var data = files.Read(project, id);
        if (fingerprints.Any(hash => !data.Cases.Any(c => c.Fingerprint == hash)))
        {
            throw new FlowException("A case changed. Check the latest draft and select it again.");
        }

        files.Select(project, id, fingerprints.Distinct().ToArray());
    }
}
