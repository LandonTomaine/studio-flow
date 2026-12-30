using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.PublishDemo;

public sealed record DemoUpload(string Name, string Url, string Sha256);

public sealed record DemoPull(string Target, int Number, string Revision);

public interface IDemoAttachments
{
    Task<DemoUpload> Attach(Scope scope, Ticket ticket, string directory, string file, CancellationToken ct);
    Task<DemoUpload> AttachToPull(Workspace project, Ticket ticket, string directory, string file, DemoPull pull, CancellationToken ct);
    Task<string> Verify(Workspace project, Ticket ticket, DemoUpload demo, DemoPull? pull, CancellationToken ct);
}

// An explicit tool for Codex. No run transitions, review decisions or board moves.
public sealed class PublishDemo(CheckPosition position, IDemoAttachments? attachments)
{
    public async Task<string> Handle(Workspace project, int? feature, int story, string directory, string file,
        CancellationToken ct, DemoPull? pull = null)
    {
        if (attachments is null)
        {
            throw new FlowException("Demo uploads are unavailable on this board.");
        }

        async Task<Ticket> Read(string action)
        {
            var check = await position.Handle(project, feature, story, ct);
            if (!check.Allowed || check.Verified is not { Rev: > 0 } verified)
            {
                throw new FlowException($"Cannot {action} the demo on #{story}. {check.Message}", check.Denied);
            }

            return verified;
        }

        var ticket = await Read("attach");
        var demo = pull is null
            ? await attachments.Attach(project.Map.Scope, ticket, directory, file, ct)
            : await attachments.AttachToPull(project, ticket, directory, file, pull, ct);
        return await attachments.Verify(project, await Read("verify"), demo, pull, ct);
    }
}
