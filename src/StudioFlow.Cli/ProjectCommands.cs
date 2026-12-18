using System.Text.Json;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.FinishSetup;
using StudioFlow.Infrastructure.Storage;

internal static class ProjectCommands
{
    public static async Task<object> Run(FinishSetup setup, string key, string[] args, CancellationToken ct)
    {
        if (args is ["preview-hook", var name, var version])
        {
            return setup.PreviewCompletion(key, name, version);
        }

        var state = args switch
        {
            [] => setup.Status(key),
            ["inspect", "--confirmed", var stamp, var plan] => await setup.Inspect(key, stamp, plan, ct),
            ["inspect", ..] => throw new FlowException("Read the current step. To record the docs review, use inspect --confirmed STAMP \"APPROVED DRAFTS OR NO CHANGES\"."),
            ["policies", var target] => await setup.Policies(key, target, ct),
            ["reviewed", "--confirmed", var stamp] => await setup.Reviewed(key, stamp, ct),
            ["install-hook", var target, "--confirmed", var stamp, var plan] =>
                setup.InstallCompletion(key, target, stamp, plan),
            ["install-push", var target, "--confirmed", var stamp, var command, .. var fix] when fix.Length <= 1 =>
                await setup.InstallPush(key, target, stamp, command, fix.SingleOrDefault(), ct),
            ["verify", var target, "--confirmed", var stamp, .. var commands] =>
                await setup.Verify(key, target, stamp, commands, ct),
            [var choice, var target, "--confirmed", var stamp, var value] =>
                setup.Decide(key, stamp, target, choice, value),
            _ => throw new FlowException("Read the current setup step. Confirm just the pending choice in Codex.")
        };
        var step = SetupStatus.Groups.SelectMany(g => g.Steps).SingleOrDefault(s => s.Number == state.Step);
        return new
        {
            state.Step,
            state.Title,
            step?.Why,
            Checklist = state.Checklist().Select(item => new { item.Step.Number, item.Step.Title, item.Step.Optional, item.Status }),
            state.Stamp,
            state.Problem,
            state.CanSave,
            MapFile = state.Plan is not null || state.Review is not null ? state.MapFile : null,
            state.Project.Home,
            state.Project.Directories,
            state.Project.Setup,
            Coverage = state.Coverage.Select(c => new
            {
                c.Target,
                c.Source,
                c.Stamp,
                c.Pending,
                c.Issue,
                Relevant = c.Rows.Where(r => r.Suggested).Select(r => new { r.Check.Name, r.Check.Why, r.Decision, r.Note })
            }),
            Current = JsonSerializer.SerializeToElement(state.Project.Map, LocalFiles.Json),
            Proposed = JsonSerializer.SerializeToElement(state.Plan, LocalFiles.Json)
        };
    }
}
