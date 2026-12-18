using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class NativeReviewTests
{
    private static JsonElement Data(object data) => JsonSerializer.SerializeToElement(data);

    [Fact]
    public async Task NativeReview_ShouldKeepInstalledControls_WhenNoOverrideIsSelected()
    {
        using var f = new RunnerFixture();
        var run = await f.Add();
        var start = NativeReview.Arguments(run, null);
        Assert.Equal(["cwd", "ephemeral"], start.Keys.Order());
        Assert.Equal(run.Worktree, start["cwd"]);
        Assert.Equal(false, start["ephemeral"]);
        var existing = run with { Thread = f.Original };
        var resume = NativeReview.Arguments(existing, null);
        Assert.Equal(["cwd", "threadId"], resume.Keys.Order());
        Assert.Equal(f.Original.ToString("D"), resume["threadId"]);
        Assert.False(NativeReview.Confirmed(existing, null, Data(new { approvalsReviewer = "user" })));
        Assert.False(NativeReview.Confirmed(run, null, Data(new { })));
        var known = existing with { OriginalReviewer = Reviewer.User };
        Assert.True(NativeReview.Confirmed(known, null, Data(new { approvalsReviewer = "user" })));
        Assert.False(NativeReview.Confirmed(known, null, Data(new { approvalsReviewer = "auto_review" })));
        Assert.False(NativeReview.Confirmed(known, null, Data(new { })));
        Assert.Throws<FlowException>(() => NativeReview.Arguments(known, Reviewer.AutoReview));
        Assert.Throws<FlowException>(() => NativeReview.Arguments(run, Reviewer.AutoReview));
    }

    [Fact]
    public async Task NativeReview_ShouldRequireTheOriginalThread_WhenUsingAnUnconsumedAttempt()
    {
        using var f = new RunnerFixture();
        var run = (await f.Add()) with
        {
            Stage = Stage.Driving,
            Thread = f.Original,
            OriginalReviewer = Reviewer.User,
            Review = new(f.Original, Guid.NewGuid(), Reviewer.User, false)
        };
        var values = NativeReview.Arguments(run, Reviewer.AutoReview);
        Assert.Equal("auto_review", values["approvalsReviewer"]);
        Assert.Equal(3, values.Count);
        Assert.Equal(run.Worktree, values["cwd"]);
        Assert.Equal(f.Original.ToString("D"), values["threadId"]);
        Assert.True(NativeReview.Confirmed(run, Reviewer.AutoReview, Data(new { approvalsReviewer = "auto_review" })));
        Assert.False(NativeReview.Confirmed(run, Reviewer.AutoReview, Data(new { approvalsReviewer = "user" })));
        Assert.False(NativeReview.Confirmed(run, Reviewer.AutoReview, Data(new { })));
        foreach (var invalid in new[]
        {
            run with { Hold = Hold.Stopped }, run with { Purpose = Purpose.Feedback },
            run with { Pending = ["new"] }, run with { Dispatch = run.Review.Dispatch },
            run with { Thread = Guid.NewGuid() }, run with { ActiveTurn = "one" },
            run with { Review = run.Review with { Restored = true } }
        })
        {
            Assert.Throws<FlowException>(() => NativeReview.Arguments(invalid, Reviewer.AutoReview));
        }

        var reset = NativeReview.Arguments(run with { Hold = Hold.TakenOver }, Reviewer.User);
        Assert.Equal(3, reset.Count);
        Assert.Equal("user", reset["approvalsReviewer"]);
        Assert.Equal(f.Original.ToString("D"), reset["threadId"]);
        Assert.Throws<FlowException>(() => NativeReview.Arguments(run with { Thread = Guid.NewGuid() }, Reviewer.User));
        Assert.Throws<FlowException>(() => NativeReview.Arguments(run with { ActiveTurn = "one" }, Reviewer.User));
    }

    [Fact]
    public void NativeReview_ShouldReportOnlyKnownControls_WhenReadingCodex()
    {
        var result = NativeReview.Describe(Data(new
        {
            approvalsReviewer = "user",
            approvalPolicy = "on-request",
            sandbox = new { type = "readOnly", networkAccess = false, privateData = "EXAMPLE" }
        }));
        Assert.Contains("User", result);
        Assert.Contains("on request", result);
        Assert.Contains("read-only", result);
        Assert.Contains("network off", result);
        Assert.DoesNotContain("EXAMPLE", result);
        Assert.DoesNotContain("EXAMPLE", NativeReview.Describe(Data(new
        {
            approvalsReviewer = "EXAMPLE",
            approvalPolicy = new { detail = "EXAMPLE" },
            sandbox = new { type = "EXAMPLE" }
        })));
    }

    [Theory]
    [InlineData("approved", true)]
    [InlineData("denied", false)]
    [InlineData("timedOut", false)]
    [InlineData("aborted", false)]
    [InlineData("unknown", false)]
    public void NativeReview_ShouldStopAndRedact_WhenReviewIsUnknownOrFailed(string status, bool approved)
    {
        var request = Data(new
        {
            action = new { command = "secret=EXAMPLE", cwd = "EXAMPLE" },
            review = new { status, rationale = "EXAMPLE" }
        });
        var review = NativeReview.Event("item/autoApprovalReview/completed", request);
        Assert.NotNull(review);
        Assert.Equal(approved, review.Passed);
        Assert.Null(review.Command);
        Assert.DoesNotContain("EXAMPLE", review.Text);
        Assert.Null(NativeReview.Event("item/reasoning/textDelta", request));
        Assert.Null(NativeReview.Event("item/autoApprovalReview/started", request)?.Passed);
    }

    [Fact]
    public async Task NativeReview_ShouldKeepIdentityAndStop_WhenTheReviewerDiffers()
    {
        using var f = new RunnerFixture { ReviewerMismatch = true };
        var run = await f.Add();
        await f.Driver.Handle(run.Id, default);
        var state = f.Runs.Get(run.Id);
        Assert.Equal(f.Original, state.Thread);
        Assert.Equal(Stage.Blocked, state.Stage);
        Assert.Contains("reviewer", state.Message);
        Assert.Equal(0, f.Turns);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
    }

    [Fact]
    public async Task NativeReview_ShouldPreventRedispatch_WhenACrashFollowsAStop()
    {
        using var f = new RunnerFixture();
        var request = await f.Add();
        f.Runs.Update(request.Id, r => r with
        {
            Thread = f.Original,
            ActiveTurn = "turn-1",
            Dispatch = Guid.NewGuid(),
            PermissionStopped = true,
            Stage = Stage.Driving
        });
        await f.Driver.Handle(request.Id, default);
        var blocked = f.Runs.Get(request.Id);
        Assert.True(blocked.UnconfirmedTurn);
        Assert.True(blocked.PermissionStopped);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Equal(0, f.Connections);
        Assert.Equal(0, f.Turns);
        f.Controls.ConfirmStopped(request.Id);
        await f.Driver.Handle(request.Id, default);
        Assert.True(f.Runs.Get(request.Id).PermissionStopped);
        Assert.True(f.Runs.Get(request.Id).Held);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        var resumed = await f.Controls.Resume(Pilot.Work, request.Id, default);
        Assert.False(resumed.PermissionStopped);
        Assert.Equal(f.Original, resumed.Thread);
    }

    [Fact]
    public async Task NativeReview_ShouldPreserveDenial_WhenTheTurnReportsCompletion()
    {
        using var f = new RunnerFixture { Denied = true };
        var run = await f.Add();
        await f.Driver.Handle(run.Id, default);
        var state = f.Runs.Get(run.Id);
        Assert.Equal(f.Original, state.Thread);
        Assert.Equal(Stage.Blocked, state.Stage);
        Assert.Equal(1, state.NativeReviewStops);
        Assert.True(state.PermissionStopped);
        Assert.Equal(0, state.NativeApprovals);
        Assert.Contains("denied", state.Message);
        Assert.Equal(1, f.Turns);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Null(state.Dispatch);
        Assert.Null(state.ActiveTurn);
    }
}
