using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Storage;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class QueueSettingsTests
{
    private static readonly QueueSettings Auto = new("beta", "persistent", Reviewer.AutoReview);
    private static readonly QueueSettings Manual = new("alpha", "medium", Reviewer.User);

    [Fact]
    public async Task QueueSettings_ShouldFreezeLocalDefaults_WhenQueueing()
    {
        using var first = new RunnerFixture();
        using var other = new RunnerFixture();
        await first.Defaults.Save(Auto, default);
        Assert.Equal(Auto, (await first.Defaults.Show(default)).Defaults);
        Assert.Equal(new QueueSettings(), (await other.Defaults.Show(default)).Defaults);
        var queued = await first.Add();
        Assert.Equal(Auto, queued.Settings);
        await first.Defaults.Save(Manual, default);
        Assert.Equal(Auto, first.Runs.Get(queued.Id).Settings);
        Assert.Throws<FlowException>(() => first.Runs.Update(queued.Id, r => r with { Settings = Manual }));
        Assert.Throws<FlowException>(() => first.Driver.SelectAutoReview(queued));
        await first.Deliver(queued.Id);
        var delivered = first.Runs.Get(queued.Id);
        Assert.Equal(Stage.Watching, delivered.Stage);
        Assert.Equal(Auto, delivered.ConfirmedSettings);
        Assert.Equal(Reviewer.User, first.CurrentReviewer);
        Assert.True(delivered.Review?.Restored);
        Assert.Equal([null, Reviewer.AutoReview, null, Reviewer.User, null, null, Reviewer.AutoReview, null, Reviewer.User, null], first.Requests);
        Assert.Equal([Auto, Auto], first.Executed);
        Assert.Throws<FlowException>(() => first.Runs.Update(queued.Id, r => r with { ConfirmedSettings = Manual }));
        Assert.Equal(Manual, (await first.Defaults.Show(default)).Defaults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueueSettings_ShouldPreserveOverrides_WhenResumingOrFollowingUp(bool manual)
    {
        using var f = new RunnerFixture();
        var original = manual ? Auto : Manual;
        var ticket = manual ? Manual : Auto;
        await f.Defaults.Save(original, default);
        var id = (await f.Add(ticket)).Id;
        Assert.Equal(original, (await f.Defaults.Show(default)).Defaults);
        f.Controls.Suspend(id, Hold.Paused);
        await f.Defaults.Save(new(), default);
        await f.Controls.Resume(Pilot.Work, id, default);
        await f.Deliver(id);
        var first = f.Runs.Get(id);
        Assert.Equal(Stage.Watching, first.Stage);
        Assert.Equal(ticket, first.Settings);
        Assert.Equal(ticket, first.ConfirmedSettings);
        Assert.Equal(Reviewer.User, f.CurrentReviewer);
        f.Page = f.Current(reviewed: false, comments: [new("one", "Check long titles")]);
        f.Advance();
        await f.Watch.Poll(default);
        await f.Deliver(id);
        var last = f.Runs.Get(id);
        Assert.Equal(Stage.Watching, last.Stage);
        Assert.Equal(ticket, last.Settings);
        Assert.Equal(ticket, last.ConfirmedSettings);
        Assert.Equal(first.Thread, last.Thread);
        Assert.Equal(first.Pr, last.Pr);
        Assert.Single(last.Handled);
        Assert.Equal(3, f.Turns);
        Assert.All(f.TurnReviewers, reviewer => Assert.Equal(ticket.Reviewer, reviewer));
        Assert.All(f.Executed, applied => Assert.Equal(ticket, applied));
        Assert.Single(f.ThreadIds, thread => thread is null);
        Assert.Equal(Reviewer.User, f.CurrentReviewer);
        if (manual)
        {
            Assert.Null(last.Review);
            Assert.All(f.Requests, Assert.Null);
        }
        else
        {
            Assert.True(last.Review?.Restored);
            Assert.NotEqual(first.Review?.Dispatch, last.Review?.Dispatch);
        }
        int before = f.ModelReads;
        f.Advance();
        await f.Watch.Poll(default);
        Assert.Equal(before, f.ModelReads);
        Assert.Equal(3, f.Turns);
    }

    [Fact]
    public async Task QueueSettings_ShouldRestoreAutoReview_WhenManualWorkEnds()
    {
        using var f = new RunnerFixture { CurrentReviewer = Reviewer.AutoReview };
        var id = (await f.Add(Manual)).Id;
        await f.Deliver(id);
        var result = f.Runs.Get(id);
        Assert.Equal(Stage.Watching, result.Stage);
        Assert.Equal([null, Reviewer.User, null, Reviewer.AutoReview, null, null, Reviewer.User, null, Reviewer.AutoReview, null], f.Requests);
        Assert.Equal([Reviewer.User, Reviewer.User], f.TurnReviewers);
        Assert.Equal(Reviewer.AutoReview, f.CurrentReviewer);
        Assert.True(result.Review?.Restored);
        Assert.Equal("auto_review", NativeReview.Arguments(result with { Review = result.Review! with { Restored = false } },
            Reviewer.AutoReview)["approvalsReviewer"]);
    }

    [Fact]
    public async Task QueueSettings_ShouldInheritNativeDefaults_WhenAnOlderRunLacksSettings()
    {
        using var f = new RunnerFixture();
        var queued = await f.ExistingV1();
        var path = Path.Join(f.Folder, "runs", queued.Id.ToString("N") + ".json");
        var serialized = JsonSerializer.Serialize(queued with { Settings = null }, LocalFiles.Json);
        Assert.DoesNotContain("\"settings\"", serialized);
        File.WriteAllText(path, serialized);
        await f.Defaults.Save(Auto, default);
        await f.Driver.Handle(queued.Id, default);
        var result = f.Runs.Get(queued.Id);
        Assert.Equal(Stage.Watching, result.Stage);
        Assert.Null(result.Settings);
        Assert.Null(result.ConfirmedSettings);
        Assert.Equal(Reviewer.User, Assert.Single(f.TurnReviewers));
        Assert.Null(Assert.Single(f.Requests));
        Assert.Equal(1, f.ModelReads);
    }

    [Theory]
    [InlineData("unknown", null)]
    [InlineData("alpha", "persistent")]
    [InlineData("ALPHA", "high")]
    [InlineData(null, "medium")]
    [InlineData("alpha", "")]
    [InlineData("alpha", "high\nunsafe")]
    public async Task QueueSettings_ShouldRefuseInvalidChoices_WhenSavingOrQueueing(string? model, string? effort)
    {
        using var f = new RunnerFixture();
        await f.Defaults.Save(Manual, default);
        var settings = new QueueSettings(model, effort);
        await Assert.ThrowsAsync<FlowException>(() => f.Defaults.Save(settings, default));
        await Assert.ThrowsAsync<FlowException>(() => f.Add(settings));
        Assert.Equal(Manual, (await f.Defaults.Show(default)).Defaults);
        Assert.Empty(f.Runs.List());
    }

    [Fact]
    public async Task QueueSettings_ShouldBlockDispatch_WhenTheModelDisappears()
    {
        using var f = new RunnerFixture();
        var view = f.Defaults;
        await view.Save(Auto, default);
        var id = (await f.Add()).Id;
        Assert.Null((await view.Show(default)).Problem);
        f.Models = [f.Models[0]];
        await Assert.ThrowsAsync<FlowException>(() => view.Save(Auto, default));
        Assert.Contains("beta", (await view.Show(default)).Problem);
        await Assert.ThrowsAsync<FlowException>(() => f.Add());
        await f.Deliver(id);
        var stopped = f.Runs.Get(id);
        Assert.Equal(Stage.Blocked, stopped.Stage);
        Assert.Contains("beta", stopped.Message);
        Assert.Null(stopped.Thread);
        Assert.False(stopped.ThreadUncertain);
        Assert.Equal(0, f.Turns);
        Assert.Single(f.Runs.List());
    }

    [Theory]
    [InlineData("effort")]
    [InlineData("model")]
    [InlineData("reviewer")]
    [InlineData("unknown")]
    public async Task QueueSettings_ShouldKeepOneIdleThread_WhenConfirmationFails(string mismatch)
    {
        using var f = new RunnerFixture();
        if (mismatch == "effort")
        {
            f.WrongEffort = "medium";
        }

        if (mismatch == "model")
        {
            f.WrongModel = "alpha";
        }

        if (mismatch == "reviewer")
        {
            f.UnexpectedChoice = Reviewer.User;
        }

        if (mismatch == "unknown")
        {
            f.UnexpectedChoice = Reviewer.Unknown;
        }

        var id = (await f.Add(Auto)).Id;
        await f.Deliver(id);
        var saved = f.Runs.Get(id);
        Assert.Equal(Stage.Blocked, saved.Stage);
        Assert.Equal(f.Original, saved.Thread);
        Assert.Equal(Auto, saved.Settings);
        Assert.Null(saved.ConfirmedSettings);
        Assert.Equal(0, f.Turns);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.NotNull(saved.Message);
        if (mismatch == "unknown")
        {
            Assert.True(saved.ReviewerLocked);
        }
    }
}
