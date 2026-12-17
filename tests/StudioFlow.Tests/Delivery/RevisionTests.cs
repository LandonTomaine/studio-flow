using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class RevisionTests
{
    [Fact]
    public async Task Feedback_ShouldRequireFreshTests_WhenTheHeadIsUnchanged()
    {
        using var f = new RunnerFixture();
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        f.Page = new(true, [new("a", "Check the empty state")], f.Revision);
        f.Advance();
        await f.Watch.Poll(default);
        f.SkipTest = true;
        await f.Driver.Handle(run.Id, default);
        var blocked = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Blocked, blocked.Stage);
        Assert.Empty(blocked.Handled);
        Assert.Single(blocked.Pending);
        Assert.False(blocked.ReviewedWithFreshTest);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Equal(2, f.Turns);
        f.SkipTest = false;
        await f.Controls.Resume(Pilot.Work, run.Id, default);
        await f.Driver.Handle(run.Id, default);
        var done = f.Runs.Get(run.Id);
        Assert.Single(done.Handled);
        Assert.Equal(done.LastTurn, done.Tested?.Turn);
        Assert.Equal(Stage.Watching, done.Stage);
    }

    [Fact]
    public async Task Validation_ShouldInvalidateTheReceipt_WhenTheRemoteAdvances()
    {
        using var f = new RunnerFixture();
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        Assert.True(f.Runs.Get(run.Id).TestedHead);
        f.Page = new(true, [new("a", "Check this version")], new string('f', 40));
        f.Advance();
        await f.Watch.Poll(default);
        var stale = f.Runs.Get(run.Id);
        Assert.False(stale.TestedHead);
        Assert.Equal(Stage.Blocked, stale.Stage);
        Assert.Empty(stale.Handled);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Equal(1, f.Turns);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(3, true)]
    public void Validation_ShouldKeepCommandStatus_WhenOutputIsWithheld(int exit, bool oversized)
    {
        var thread = Guid.NewGuid();
        var cwd = Path.GetFullPath(Path.Join(Path.GetTempPath(), "validation"));
        var stream = new ActivityStream(thread, "owned", cwd);
        JsonElement Message(string status) => JsonSerializer.SerializeToElement(new
        {
            threadId = thread,
            turnId = "owned",
            item = new
            {
                id = "test",
                type = "commandExecution",
                command = "node --test",
                cwd,
                status,
                exitCode = exit,
                aggregatedOutput = "NEVER_DISPLAY"
            }
        });
        var started = Assert.Single(stream.Receive("item/started", Message("inProgress")));
        var delta = JsonSerializer.SerializeToElement(new
        {
            threadId = thread,
            turnId = "owned",
            itemId = "test",
            delta = oversized ? new string('Z', 8100) : "password=NEVER_DISPLAY\n"
        });
        var withheld = Assert.Single(stream.Receive("item/commandExecution/outputDelta", delta));
        Assert.Contains("withheld", withheld.Text);
        var finished = Assert.Single(stream.Receive("item/completed", Message(exit == 0 ? "completed" : "failed")));
        Assert.Equal("node --test", started.Command);
        Assert.Equal(started.Command, finished.Command);
        Assert.Equal(started.Item, finished.Item);
        Assert.Equal(exit == 0, finished.Passed);
        Assert.DoesNotContain("NEVER_DISPLAY", withheld.Text + finished.Text);
    }

    private static AgentEvent Start(string id) => new("Command", "node --test", Command: "node --test", Item: id);
    private static AgentEvent End(string id, bool passed) =>
        new("Command status", passed ? "exit 0" : "exit 1", Command: "node --test", Passed: passed, Item: id);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Validation_ShouldDiscardAnEarlierPass_WhenRetestingIsAmbiguous(bool overlap)
    {
        using var f = new RunnerFixture
        {
            AdditionalValidationEvents = overlap
                ? [Start("a"), Start("b"), End("b", false), End("a", true)]
                : [Start("a")]
        };
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        var unfinished = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Blocked, unfinished.Stage);
        Assert.False(unfinished.TestedHead);
        Assert.Null(unfinished.Tested);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Equal(1, f.Turns);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Validation_ShouldUseTheFinalResult_WhenRetestsAreSequential(bool pass)
    {
        using var f = new RunnerFixture
        {
            AdditionalValidationEvents = [Start("a"), End("a", !pass), Start("b"), End("b", pass)]
        };
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        var result = f.Runs.Get(run.Id);
        Assert.Equal(pass ? Stage.Watching : Stage.Blocked, result.Stage);
        Assert.Equal(pass, result.TestedHead);
        Assert.Equal(pass, result.Tested?.Passed);
        Assert.Equal("turn-1", result.Tested?.Turn);
        Assert.Equal(1, f.Turns);
    }

    [Fact]
    public void Validation_ShouldRequireTheAssignedDirectory_WhenRecordingCommands()
    {
        var thread = Guid.NewGuid();
        var cwd = Path.GetFullPath(Path.Join(Path.GetTempPath(), "work"));
        var events = new ActivityStream(thread, "turn-1", cwd);
        JsonElement Command(string dir, string command, string status) => JsonSerializer.SerializeToElement(new
        {
            threadId = thread,
            turnId = "turn-1",
            item = new { id = "cmd-1", type = "commandExecution", command, cwd = dir, status, exitCode = 0 }
        });
        var start = Assert.Single(events.Receive("item/started", Command(cwd, "node --test", "inProgress")));
        var end = Assert.Single(events.Receive("item/completed", Command(cwd, "node --test", "completed")));
        Assert.Equal("node --test", start.Command);
        Assert.Equal(start.Command, end.Command);
        Assert.Equal(start.Item, end.Item);
        Assert.True(end.Passed);
        var other = Assert.Single(events.Receive("item/completed", Command(Path.Join(cwd, "other"), "node --test", "completed")));
        Assert.Null(other.Command);
    }

    [Theory]
    [InlineData("pat=EXAMPLE")]
    [InlineData("token: EXAMPLE")]
    [InlineData("Cookie: sid=EXAMPLE")]
    [InlineData("git push https://" + "fixture:EXAMPLE" + "@example.com")]
    [InlineData("start --token EXAMPLE")]
    [InlineData("{\"secret\":\"EXAMPLE\"}")]
    public void Activity_ShouldRedactSensitiveText_WhenSecretsAppear(string sample)
    {
        Assert.DoesNotContain("EXAMPLE", VisibleActivity.Clean(sample));
    }
}
