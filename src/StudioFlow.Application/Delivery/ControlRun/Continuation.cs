using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.ControlRun;

public sealed partial class ControlRun
{
    public async Task<Run> ContinueInNewChat(Workspace workspace, Guid id, CancellationToken ct)
    {
        var original = runs.Get(id);
        if (original.Project != workspace.Key || !original.CanContinueInNewChat)
        {
            throw new FlowException("Finish the manual Codex work before continuing in Studio Flow.");
        }

        await authority.Recheck(workspace, original, ct);
        return runs.AddContinuation(original, clock.GetUtcNow());
    }
}
