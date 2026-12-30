using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.RegisterProject;
using StudioFlow.Infrastructure.Git;

namespace StudioFlow.Infrastructure.Storage;

public sealed class FeatureFilesStore(LocalFiles local, Checkout checkout) : IFeatureFiles
{
    private static string Folder(int id) => id > 0 ? $"studioflow/features/{id}" : throw new FlowException("Use a positive Feature ID.");
    private string Local(Workspace p, int id, string file) => local.PathFor($"projects-state/{RegisterProject.ValidKey(p.Key)}/{Folder(id)}/{file}");
    private static string Home(Workspace p, int id, string name) => LocalFiles.Under(p.Home, $"{Folder(id)}/{name}");

    public Checkpoint? Shared(Workspace project, int id) =>
        LocalFiles.Optional<Checkpoint>(Home(project, id, "checkpoint.json"))?.Validate(project.Key, id);

    public FeatureFiles Read(Workspace project, int id)
    {
        var shared = Shared(project, id);
        var pending = LocalFiles.Optional<Checkpoint>(Local(project, id, "approval.json"))?.Validate(project.Key, id);
        var docs = new Dictionary<string, string>();
        foreach (string name in Workflow.Required.Keys.Append(Workflow.StoryDraft))
        {
            string path = Home(project, id, name);
            if (File.Exists(path))
            {
                docs[name] = LocalFiles.ReadText(path);
            }
        }
        var cases = LocalFiles.Optional<CaseDraft[]>(Home(project, id, "cases.json")) ?? [];
        if (cases.Any(c => c is null || string.IsNullOrWhiteSpace(c.Title) || string.IsNullOrWhiteSpace(c.Steps)
            || string.IsNullOrWhiteSpace(c.Expected) || c.ExistingId <= 0 || !RegisterProject.SafeRelative(c.Key))
            || cases.DistinctBy(c => c.Key).Count() != cases.Length)
        {
            throw new FlowException("Give every draft case a unique key, title, steps and expected result.");
        }

        return new(shared, pending, docs, cases, LocalFiles.Optional<string[]>(Local(project, id, "selection.json")) ?? [],
            LocalFiles.Optional<string>(Local(project, id, "activity.json")));
    }

    public DeliveryCheck? Checked(Workspace project, int feature, int story) =>
        LocalFiles.Optional<DeliveryCheck>(Local(project, feature, $"check-{story}.json"));

    public void SaveCheck(Workspace project, int feature, int story, DeliveryCheck check) =>
        LocalFiles.Write(Local(project, feature, $"check-{story}.json"), check);

    public void SavePending(Workspace project, Checkpoint approved) =>
        LocalFiles.Write(Local(project, approved.Feature, "approval.json"), approved);

    public void Prepare(Workspace project, Checkpoint checkpoint)
    {
        if (checkpoint.PublicationPending)
        {
            throw new FlowException("Required publication is still pending.");
        }

        LocalFiles.Write(Home(project, checkpoint.Feature, "checkpoint.json"), checkpoint);
        File.Delete(Local(project, checkpoint.Feature, "approval.json"));
    }

    public void Select(Workspace project, int id, string[] keys) => LocalFiles.Write(Local(project, id, "selection.json"), keys);

    public void Activity(Workspace project, int id, string message)
    {
        if (message.Length > 280 || message.Any(char.IsControl))
        {
            throw new FlowException("Use a short, single-line activity summary.");
        }

        LocalFiles.Write(Local(project, id, "activity.json"), message);
    }

    public Task<GitProof> Inspect(Workspace project, Checkpoint checkpoint, CancellationToken ct) =>
        checkout.Inspect(project, Folder(checkpoint.Feature), checkpoint, ct);
}
