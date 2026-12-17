using System.Text.Json;
using StudioFlow.Application.Delivery.WorkInCodex;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.FinishSetup;
using StudioFlow.Infrastructure;
using StudioFlow.Infrastructure.Codex;

namespace StudioFlow.Tests.Projects;

public sealed partial class FinishSetupTests
{
    private readonly Guid thread = Guid.NewGuid();
    private readonly Guid turn = Guid.NewGuid();
    private readonly StoryDraft draft = new("pilot", 10, 11, "app");

    private JsonElement Event(Studio app, string text, bool retry = false, bool submit = false, Guid? who = null, string? folder = null)
    {
        var input = JsonSerializer.SerializeToElement(new
        {
            session_id = who ?? thread,
            turn_id = turn,
            cwd = folder ?? fixture.Folder,
            hook_event_name = submit ? "UserPromptSubmit" : "Stop",
            prompt = submit ? text : "",
            last_assistant_message = submit ? null : text,
            stop_hook_active = retry
        });
        return JsonSerializer.SerializeToElement(CompletionHook.Respond(app.Files, fixture.Folder, input));
    }

    private async Task<SetupStatus> Complete(Studio app)
    {
        var review = await Plan(app);
        await app.Setup.Save("pilot", review.Stamp, review.Project.Directories, default);
        return await app.Setup.Verify("pilot", "app", app.Setup.Status("pilot").Stamp, [Fast], default);
    }

    [Fact]
    public async Task CompletionHook_ShouldNeverOverwriteLocalSettings_WhenTheDeveloperReviewsAnInstall()
    {
        using var app = Open();
        var done = await Complete(app);
        Assert.Throws<FlowException>(() => app.Setup.PreviewCompletion("pilot", "app", done.Stamp));
        var bin = Path.Join(fixture.Folder, "src/StudioFlow.Cli/bin/Release/net11.0");
        Directory.CreateDirectory(bin);
        await File.WriteAllTextAsync(Path.Join(bin, "StudioFlow.Cli.dll"), "fixture");
        var plan = CompletionHook.Preview(fixture.Folder, app.Files);
        Assert.False(File.Exists(plan.File));
        Assert.Throws<FlowException>(() => CompletionHook.Install(plan, "unreviewed"));
        Assert.False(File.Exists(plan.File));
        CompletionHook.Install(plan, plan.Stamp);
        Assert.True(CompletionHook.Preview(fixture.Folder, app.Files).Exists);
        var current = await File.ReadAllTextAsync(plan.File);
        Assert.Contains("UserPromptSubmit", current);
        Assert.Contains("Stop", current);
        Assert.DoesNotContain(Fast, current);
        Assert.DoesNotContain("turn/start", current);
        await File.WriteAllTextAsync(plan.File, "existing");
        Assert.Throws<FlowException>(() => CompletionHook.Install(plan, plan.Stamp));
        Assert.Throws<FlowException>(() => CompletionHook.Preview(fixture.Folder, app.Files));
        Assert.Equal("existing", await File.ReadAllTextAsync(plan.File));
    }

    private async Task EnableFixture(Studio app)
    {
        var done = await Complete(app);
        Event(app, draft.Prompt, submit: true);
        Assert.Equal("{}", Event(app, "Ready for review").ToString());
        var state = app.Setup.Decide("pilot", done.Stamp, "app", "hook", "request");
        var current = state.Project;
        var setup = current.Setup!;
        // Isolate native configuration from the real product checkout. Only this fixture profile is enabled.
        var approved = setup with { Repos = [setup.Repos![0] with { Hook = HookChoice.Installed }] };
        app.Projects.Update(current, current with { Setup = approved });
    }

    [Fact]
    public async Task CompletionHook_ShouldKeepBugAndStorySeparate_WhenTheirNumericIdsMatch()
    {
        using var app = Open();
        await EnableFixture(app);
        var bug = draft with { Type = "Bug", Feature = null };
        Event(app, bug.Prompt, submit: true);
        Assert.Equal("block", Event(app, "Ready for review").GetProperty("decision").GetString());
        await Assert.ThrowsAsync<FlowException>(() => CompletionHook.Check(app, thread, bug with { Type = "User Story" }, Fast, default));
        Assert.Contains("(1 passing)", await CompletionHook.Check(app, thread, bug, Fast, default));
        Assert.Equal("{}", Event(app, "Ready for review").ToString());
    }

    [Fact]
    public async Task CompletionHook_ShouldScopeOneRetryToTheInteractiveHandoff_WhenTestsAreMissingOrStale()
    {
        using var app = Open();
        await EnableFixture(app);
        const string claim = "Ready for review. I ran the tests.";
        Event(app, draft.Prompt + " extra", submit: true);
        Event(app, draft.Prompt, submit: true, folder: Repo);
        Assert.Equal("{}", Event(app, claim).ToString());
        Event(app, draft.Prompt, submit: true);
        Assert.Equal("{}", Event(app, "Do you approve editing this ticket?").ToString());
        Assert.Equal("{}", Event(app, claim, who: Guid.NewGuid()).ToString());
        Assert.Equal("block", Event(app, claim).GetProperty("decision").GetString());
        var halted = Event(app, claim, retry: true);
        Assert.False(halted.GetProperty("continue").GetBoolean());
        Assert.False(halted.TryGetProperty("decision", out _));
        Assert.Equal("block", Event(app, (draft with { Story = 12 }).Prompt, submit: true).GetProperty("decision").GetString());
        await Assert.ThrowsAsync<FlowException>(() => CompletionHook.Check(app, thread, draft, "npm test", default));
        await Assert.ThrowsAsync<FlowException>(() => CompletionHook.Check(app, thread, draft with { Story = 12 }, Fast, default));
        await Assert.ThrowsAsync<FlowException>(() => CompletionHook.Check(app, Guid.NewGuid(), draft, Fast, default));
        Assert.Contains("(1 passing)", await CompletionHook.Check(app, thread, draft, Fast, default));
        Assert.Equal("{}", Event(app, claim).ToString());
        Assert.Contains("already passed", await CompletionHook.Check(app, thread, draft, Fast, default));
        await File.AppendAllTextAsync(Path.Join(Repo, "stock.test.mjs"), "\nthrow Error('fixture failure');");
        Assert.Equal("block", Event(app, claim).GetProperty("decision").GetString());
        await Git("commit", "-am", "Simulate a failing revision");
        await Assert.ThrowsAsync<FlowException>(() => CompletionHook.Check(app, thread, draft, Fast, default));
        Assert.Contains("failed", Event(app, claim).GetProperty("reason").GetString());
        Assert.Empty(app.Runs.List());
        Assert.False(File.Exists(Hook));
    }
}
