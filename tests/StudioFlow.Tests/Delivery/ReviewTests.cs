using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class ReviewTests
{
    [Fact]
    public async Task Review_ShouldDeduplicateFiveMinutePolls_WhenTheRunnerRestarts()
    {
        using var f = new RunnerFixture();
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(Stage.Watching, f.Runs.Get(run.Id).Stage);
        f.Advance(4);
        await f.Watch.Poll(default);
        Assert.Equal(0, f.Reviews);
        f.Page = new(true, [new("a", "system", System: true), new("b", "removed", Deleted: true), new("c", "own", Own: true)], f.Revision);
        f.Advance(1);
        await f.Watch.Poll(default);
        Assert.Equal(1, f.Reviews);
        Assert.Equal(1, f.Turns);
        f.Page = new(true, [new("x", "Try an empty query"), new("y", "Keep keyboard focus")], f.Revision);
        f.Advance();
        await f.Watch.Poll(default);
        Assert.Equal(2, f.Runs.Get(run.Id).Pending.Length);
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(2, f.Turns);
        Assert.Equal(f.Original, f.ThreadIds.Last());
        Assert.Equal(2, f.Runs.Get(run.Id).Handled.Length);
        f.Advance();
        await f.Watch.Poll(default);
        Assert.Equal(Stage.Watching, f.Runs.Get(run.Id).Stage);
        Assert.Equal(2, f.Turns);
        f.Page = f.Page with { Active = false };
        f.Advance();
        await f.Watch.Poll(default);
        var reads = f.Reviews;
        f.Advance(30);
        await f.Watch.Poll(default);
        Assert.Equal(Stage.Closed, f.Runs.Get(run.Id).Stage);
        Assert.Equal(reads, f.Reviews);
    }

    [Fact]
    public async Task Feedback_ShouldNotStartWork_WhenPositionOrAccessIsInvalid()
    {
        using var f = new RunnerFixture();
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        f.Controls.Suspend(run.Id, Hold.TakenOver);
        f.Page = new(true, [new("x", "Fix empty state")], f.Revision);
        f.Advance();
        await f.Watch.Poll(default);
        Assert.Equal(0, f.Reviews);
        await f.Controls.Resume(Pilot.Work, run.Id, default);
        await f.Driver.Handle(run.Id, default);
        f.Advance();
        await f.Watch.Poll(default);
        f.Pilot.Stale = true;
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(1, f.Turns);
        Assert.Equal(Stage.Blocked, f.Runs.Get(run.Id).Stage);
        Assert.Empty(f.Runs.Get(run.Id).Handled);
    }

    [Fact]
    public async Task Recovery_ShouldReuseWorkAndPr_WhenTheReceiptIsPresent()
    {
        using var f = new RunnerFixture();
        var run = await f.ExistingV1();
        await f.Driver.Handle(run.Id, default);
        var saved = f.Runs.Update(run.Id, r => r with { Stage = Stage.Driving, ActiveTurn = null });
        await f.Driver.Handle(run.Id, default);
        var recovered = f.Runs.Get(run.Id);
        Assert.Equal(saved.Pr, recovered.Pr);
        Assert.Equal(saved.Branch, recovered.Branch);
        Assert.Equal(saved.Thread, recovered.Thread);
        Assert.Equal(1, f.Created);
        Assert.Equal(1, f.Turns);
        f.Runs.Update(run.Id, r => r with { Stage = Stage.Driving, ActiveTurn = "turn-1", Dispatch = Guid.NewGuid(), Hold = Hold.TakenOver, Interruption = Interruption.Pending });
        f.StillRunning = true;
        await f.Driver.Handle(run.Id, default);
        Assert.True(f.Interrupted);
        Assert.Equal(Interruption.Confirmed, f.Runs.Get(run.Id).Interruption);
        Assert.Equal(1, f.Turns);
    }

    [Fact]
    public void Activity_ShouldShowOnlyPublicProgress_WhenThePlanRepeats()
    {
        var thread = Guid.NewGuid();
        var stream = new ActivityStream(thread, "owned", "test");
        JsonElement Plan(string turn, string step) => JsonSerializer.SerializeToElement(new
        {
            threadId = thread,
            turnId = turn,
            explanation = "NEVER_DISPLAY",
            plan = new[] { new { status = "completed", step = "NEVER_DISPLAY" }, new { status = "inProgress", step } }
        });
        const string update = "turn/plan/updated";
        Assert.Empty(stream.Receive(update, Plan("foreign", "Other scope")));
        var current = Plan("owned", "Check layout in Edge");
        var item = Assert.Single(stream.Receive(update, current));
        Assert.Contains("2 of 2", item.Text);
        Assert.Contains("Check layout", item.Text);
        Assert.DoesNotContain("NEVER_DISPLAY", item.Text);
        Assert.Empty(stream.Receive(update, current));
        var redacted = Assert.Single(stream.Receive(update, Plan("owned", "secret=NEVER_DISPLAY")));
        Assert.DoesNotContain("NEVER_DISPLAY", redacted.Text);
    }

    [Fact]
    public void Activity_ShouldWithholdArgumentsAndOutput_WhenAuthorizationIsSensitive()
    {
        var thread = Guid.NewGuid();
        var stream = new ActivityStream(thread, "owned", "test");
        var item = new
        {
            type = "commandExecution",
            id = "cmd",
            cwd = "test",
            command = "git -c http.extraheader=Authorization:EXAMPLE push",
            status = "completed",
            exitCode = 0,
            aggregatedOutput = "DO_NOT_DISPLAY"
        };
        var message = JsonSerializer.SerializeToElement(new { threadId = thread, turnId = "owned", item });
        var start = Assert.Single(stream.Receive("item/started", message));
        Assert.Contains("Git command", start.Text);
        Assert.DoesNotContain("EXAMPLE", start.Text);
        Assert.Null(start.Command);
        var partial = JsonSerializer.SerializeToElement(new { threadId = thread, turnId = "owned", itemId = "cmd", delta = "DO_NOT_DISPLAY\n" });
        Assert.Empty(stream.Receive("item/commandExecution/outputDelta", partial));
        var end = Assert.Single(stream.Receive("item/completed", message));
        Assert.Equal("Command status", end.Kind);
        Assert.True(end.Passed);
        Assert.Null(end.Command);
        Assert.DoesNotContain("DO_NOT_DISPLAY", end.Text);
    }

    [Theory]
    [InlineData("read", "Read files")]
    [InlineData("listFiles", "List files")]
    [InlineData("search", "Search files")]
    [InlineData("DO_NOT_DISPLAY", "Run tests")]
    public void Activity_ShouldShowOnlyTheCategory_WhenCommandDetailsAreSensitive(string action, string label)
    {
        var thread = Guid.NewGuid();
        var stream = new ActivityStream(thread, "owned", Path.GetTempPath());
        var item = new
        {
            type = "commandExecution",
            id = "cmd",
            command = "$env:AUTH_TOKEN='DO_NOT_DISPLAY'; dotnet test",
            commandActions = new[] { new { type = action, command = "DO_NOT_DISPLAY", path = "DO_NOT_DISPLAY" } }
        };
        var data = JsonSerializer.SerializeToElement(new { threadId = thread, turnId = "owned", item });
        var start = Assert.Single(stream.Receive("item/started", data));
        Assert.Equal(label + VisibleActivity.WithheldCommandDetails, start.Text);
        Assert.Null(start.Command);
    }

    [Fact]
    public void Activity_ShouldFilterSecrets_WhenMessagesSpanSeveralChunks()
    {
        var thread = Guid.NewGuid();
        var stream = new ActivityStream(thread, "owned", "test");
        var item = new { id = "1", type = "reasoning", content = "NEVER_DISPLAY", summary = new[] { "Checking behavior." } };
        var data = JsonSerializer.SerializeToElement(new { threadId = thread, turnId = "owned", item });
        var entry = Assert.Single(stream.Receive("item/completed", data));
        Assert.Equal("Checking behavior.", entry.Text);
        Assert.Empty(stream.Receive("item/reasoning/textDelta", data));
        Assert.Empty(stream.Receive("item/agentMessage/delta", data));
        JsonElement Delta(string value) => JsonSerializer.SerializeToElement(new { threadId = thread, turnId = "owned", itemId = "2", delta = value });
        Assert.Empty(stream.Receive("item/commandExecution/outputDelta", Delta("Authoriz")));
        var line = Assert.Single(stream.Receive("item/commandExecution/outputDelta", Delta("ation: Bearer PLACEHOLDER\n")));
        Assert.DoesNotContain("PLACEHOLDER", line.Text);
    }
}
