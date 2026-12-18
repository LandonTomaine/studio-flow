using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.PublishDemo;

public sealed record DemoUpload(string Name, string Url, string Sha256);

public interface IDemoAttachments
{
    Task<DemoUpload> Attach(Scope scope, Ticket ticket, string directory, string file, CancellationToken ct);
    Task<string> Verify(Scope scope, Ticket ticket, DemoUpload demo, CancellationToken ct);
}

// An explicit tool for Codex. No run transitions, PR changes or delivery approvals.
public sealed class PublishDemo(CheckPosition position, IDemoAttachments? attachments)
{
    public async Task<string> Handle(Workspace project, int? feature, int story, string directory, string file, CancellationToken ct)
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

        var scope = project.Map.Scope;
        var ticket = await Read("attach");
        var demo = await attachments.Attach(scope, ticket, directory, file, ct);
        return await attachments.Verify(scope, await Read("verify"), demo, ct);
    }
}
