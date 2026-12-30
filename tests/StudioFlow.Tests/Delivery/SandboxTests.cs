using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class SandboxTests
{
    [Theory]
    [InlineData("readOnly")]
    [InlineData("workspaceWrite")]
    public async Task Runner_ShouldStartOneTurn_WhenCodexConfirmsAConstrainedSandbox(string mode)
    {
        using var fixture = new RunnerFixture { CodexDelivery = true };
        var queued = await fixture.Add();
        fixture.Sandbox = mode == "readOnly"
            ? new { type = mode }
            : new { type = mode, writableRoots = new[] { queued.Worktree }, networkAccess = false, excludeSlashTmp = true };

        await fixture.Driver.Handle(queued.Id, default);

        Assert.Equal((fixture.Original, 1), (fixture.Runs.Get(queued.Id).Thread, fixture.Turns));
    }

    [Fact]
    public async Task Runner_ShouldWarnAndStartOneTurn_WhenCodexReportsFullAccess()
    {
        using var fixture = new RunnerFixture { CodexDelivery = true, Sandbox = new { type = "dangerFullAccess" } };
        var queued = await fixture.Add();

        await fixture.Driver.Handle(queued.Id, default);

        var run = fixture.Runs.Get(queued.Id);
        var warning = Assert.Single(run.Activity, entry => entry.Kind == "Permission warning");
        var dispatch = Assert.Single(run.Activity, entry => entry.Kind == "Dispatch");
        Assert.True(Array.IndexOf(run.Activity, warning) < Array.IndexOf(run.Activity, dispatch));
        Assert.Equal((fixture.Original, 1, "Codex is using Full access. It can read or change files outside this checkout."),
            (run.Thread, fixture.Turns, warning.Text));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Feedback_ShouldWarnAndRespectNativeDecisions_WhenReconnectReportsFullAccess(bool denied)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        f.RunTest = (run, send) => send(new("Delivery report", "WaitingReview", f.Runs.Get(run.Id).ActiveTurn));
        var ticket = await f.Add(new("alpha", "high", Reviewer.AutoReview));
        await f.Driver.Handle(ticket.Id, default);
        Assert.DoesNotContain(f.Runs.Get(ticket.Id).Activity, entry => entry.Kind == "Permission warning");
        await f.Controls.Resume(f.Project, ticket.Id, default);
        f.Sandbox = new { type = "dangerFullAccess" };
        f.Denied = denied;

        await f.Driver.Handle(ticket.Id, default);

        var run = f.Runs.Get(ticket.Id);
        var warning = Assert.Single(run.Activity, entry => entry.Kind == "Permission warning");
        Assert.Contains("outside this checkout", warning.Text);
        Assert.Equal((f.Original, 2, Reviewer.User, true), (run.Thread, f.Turns, f.CurrentReviewer, run.Review?.Restored));
        Assert.Equal([Reviewer.AutoReview, Reviewer.AutoReview], f.TurnReviewers);
        Assert.Equal((denied, !denied, 0), (run.PermissionStopped, run.CanCheckPrFeedback, run.NativeApprovals));
        Assert.Null(DispatchPolicy.Next([run]));
    }

    [Theory]
    [InlineData("externalSandbox")]
    [InlineData("futureMode")]
    [InlineData(null)]
    public async Task Runner_ShouldKeepTicketWithoutDispatch_WhenSandboxIsUnsafeOrUnknown(string? mode)
    {
        using var fixture = new RunnerFixture
        {
            CodexDelivery = true,
            CurrentReviewer = Reviewer.AutoReview,
            Sandbox = mode is null ? null : new { type = mode }
        };
        var queued = await fixture.Add();

        await fixture.Driver.Handle(queued.Id, default);

        var stopped = Assert.Single(fixture.Runs.List());
        Assert.Equal((queued.Id, Stage.Blocked, fixture.Original, 0, false),
            (stopped.Id, stopped.Stage, stopped.Thread, fixture.Turns, stopped.Dispatch.HasValue));
        Assert.Null(DispatchPolicy.Next([stopped]));
        Assert.Contains("before resuming", stopped.Guidance);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("\"workspaceWrite\"")]
    [InlineData("{\"type\":\"readOnly\",\"type\":\"workspaceWrite\"}")]
    [InlineData("{\"type\":\"readOnly\",\"writableRoots\":[]}")]
    [InlineData("{\"type\":\"workspaceWrite\",\"writableRoots\":null}")]
    [InlineData("{\"type\":\"workspaceWrite\",\"writableRoots\":[\"..\"]}")]
    [InlineData("{\"type\":\"workspaceWrite\",\"networkAccess\":\"false\"}")]
    [InlineData("{\"type\":\"workspaceWrite\",\"unrestricted\":true}")]
    [InlineData("{\"type\":\"dangerFullAccess\",\"writableRoots\":[]}")]
    public void Policy_ShouldRejectAmbiguousShapes_WhenReadingNativeSandbox(string json)
    {
        var cwd = Path.GetTempPath();
        var settings = JsonSerializer.SerializeToElement(new
        {
            cwd,
            sandbox = JsonSerializer.Deserialize<JsonElement>(json),
            approvalPolicy = "on-request"
        });

        var result = NativeSandbox.Read(settings, cwd);

        Assert.Equal(FileSandbox.Unverified, result);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("conflict")]
    [InlineData("case-conflict")]
    [InlineData("unverified-profile")]
    [InlineData("wrong-profile")]
    [InlineData("extended-profile")]
    [InlineData("unexpected-profile-field")]
    [InlineData("unsupported-approval")]
    [InlineData("outside")]
    [InlineData("wrong-cwd")]
    [InlineData("missing-approval")]
    [InlineData("unknown-approval")]
    public void Policy_ShouldRejectUnverifiedSettings_WhenTheEnvelopeIsIncompleteOrContradictory(string cause)
    {
        var worktree = Path.Combine(Path.GetTempPath(), "checkout");
        var sandbox = new { type = "workspaceWrite", writableRoots = new[] { cause == "outside" ? Path.GetTempPath() : worktree } };
        var settings = new Dictionary<string, object>
        {
            ["cwd"] = cause == "wrong-cwd" ? Path.GetTempPath() : worktree,
            ["approvalPolicy"] = cause == "unknown-approval" ? "future" : "on-request",
            ["sandbox"] = sandbox
        };
        if (cause == "missing")
        {
            settings.Remove("sandbox");
        }

        if (cause == "duplicate")
        {
            settings.Add("Sandbox", sandbox);
        }

        if (cause == "conflict")
        {
            settings.Add("sandboxPolicy", new { type = "dangerFullAccess" });
        }

        if (cause == "case-conflict")
        {
            settings.Add("SandboxPolicy", new { type = "dangerFullAccess" });
        }

        if (cause == "unverified-profile")
        {
            settings.Add("activePermissionProfile", new { id = "custom" });
        }

        if (cause == "wrong-profile")
        {
            settings.Add("activePermissionProfile", new { id = ":read-only" });
        }

        if (cause == "extended-profile")
        {
            settings.Add("activePermissionProfile", new { id = ":workspace", extends = "custom" });
        }

        if (cause == "unexpected-profile-field")
        {
            settings.Add("activePermissionProfile", new { id = ":workspace", extra = true });
        }

        if (cause == "unsupported-approval")
        {
            settings["approvalPolicy"] = new { granular = new { rules = true } };
        }

        if (cause == "missing-approval")
        {
            settings.Remove("approvalPolicy");
        }

        var result = NativeSandbox.Read(JsonSerializer.SerializeToElement(settings), worktree);

        Assert.Equal(FileSandbox.Unverified, result);
    }

    [Theory]
    [InlineData("workspaceWrite", ":workspace", FileSandbox.WorkspaceWrite)]
    [InlineData("readOnly", ":read-only", FileSandbox.ReadOnly)]
    public void Policy_ShouldAcceptMatchingBuiltIns_WhenApprovalIsGranular(string mode, string profile, FileSandbox expected)
    {
        var worktree = Path.Combine(Path.GetTempPath(), "checkout");
        var settings = JsonSerializer.SerializeToElement(new
        {
            cwd = worktree,
            sandbox = new { type = mode, networkAccess = true },
            activePermissionProfile = new { id = profile, extends = (string?)null },
            approvalPolicy = new { granular = new { mcp_elicitations = true, rules = false, sandbox_approval = true } }
        });

        var result = NativeSandbox.Read(settings, worktree);

        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task Runner_ShouldKeepTheQueueRecoverable_WhenPolicyReadFailsBeforeThreadCreation()
    {
        using var fixture = new RunnerFixture { CodexDelivery = true, InitializeFailed = true };
        var queued = await fixture.Add();

        await fixture.Driver.Handle(queued.Id, default);

        var stopped = Assert.Single(fixture.Runs.List());
        Assert.Equal((queued.Id, Stage.Blocked, false, false, 0),
            (stopped.Id, stopped.Stage, stopped.Thread.HasValue, stopped.ThreadUncertain, fixture.Turns));

        fixture.InitializeFailed = false;
        await fixture.Controls.Resume(fixture.Project, stopped.Id, default);
        await fixture.Driver.Handle(stopped.Id, default);

        Assert.Equal(1, fixture.Turns);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FollowUp_ShouldPreserveTheBlocker_WhenReconnectingCannotVerifyPermissions(bool unavailable)
    {
        using var fixture = new RunnerFixture { CodexDelivery = true };
        fixture.RunTest = (ticket, send) => send(new("Delivery report", "WaitingReview", fixture.Runs.Get(ticket.Id).ActiveTurn));
        var queued = await fixture.Add();
        await fixture.Driver.Handle(queued.Id, default);
        Assert.True(fixture.Runs.Get(queued.Id).CanCheckPrFeedback);
        await fixture.Controls.Resume(fixture.Project, queued.Id, default);
        fixture.InitializeFailed = unavailable;
        fixture.Sandbox = new { type = "externalSandbox" };

        await fixture.Driver.Handle(queued.Id, default);

        var stopped = fixture.Runs.Get(queued.Id);
        Assert.Equal(("Blocked", false, 1, fixture.Original),
            (stopped.Status, stopped.CanCheckPrFeedback, fixture.Turns, stopped.Thread));
    }

    [Fact]
    public async Task Recovery_ShouldRefuseAnotherTurn_WhenTheResumedSandboxIsUnverified()
    {
        using var fixture = new RunnerFixture { CodexDelivery = true, Sandbox = null, Interrupted = true };
        var queued = await fixture.Add();
        fixture.Runs.Update(queued.Id, run => run with
        {
            Stage = Stage.Driving,
            Thread = fixture.Original,
            OriginalReviewer = Reviewer.User,
            ModelTurns = 1,
            ActiveTurn = "turn-1",
            Dispatch = Guid.NewGuid(),
            NativeControls = "User · on request · read-only · network off"
        });

        await fixture.Driver.Handle(queued.Id, default);

        var stopped = fixture.Runs.Get(queued.Id);
        Assert.Equal(("Blocked", 0, fixture.Original, false), (stopped.Status, fixture.Turns, stopped.Thread, stopped.RecoveryHoldsSlot));
        Assert.Contains("sandbox", stopped.Guidance);
    }

    [Fact]
    public async Task Feedback_ShouldKeepNewCommentsPending_WhenTheLegacyThreadReturnsWithUnsupportedAccess()
    {
        using var fixture = new RunnerFixture();
        var queued = await fixture.ExistingV1();
        await fixture.Driver.Handle(queued.Id, default);
        fixture.Page = new(true, [new("feedback", "Cover the empty state.")], fixture.Revision);
        fixture.Advance();
        await fixture.Watch.Poll(default);
        fixture.Sandbox = new { type = "externalSandbox" };

        await fixture.Driver.Handle(queued.Id, default);

        var stopped = fixture.Runs.Get(queued.Id);
        Assert.Equal((Stage.Blocked, 1, "feedback"), (stopped.Stage, fixture.Turns, Assert.Single(stopped.Pending)));
    }

    [Fact]
    public async Task Publication_ShouldRequireFreshConfirmation_WhenTheSandboxChangesBetweenLegacyTurns()
    {
        using var fixture = new RunnerFixture();
        var queued = await fixture.Add();
        await fixture.Driver.Handle(queued.Id, default);
        Assert.Equal(Purpose.Publish, fixture.Runs.Get(queued.Id).Purpose);
        fixture.Sandbox = null;

        await fixture.Driver.Handle(queued.Id, default);

        var stopped = fixture.Runs.Get(queued.Id);
        Assert.Equal((Stage.Blocked, 1, 0, false),
            (stopped.Stage, fixture.Turns, fixture.Publications, DispatchPolicy.HasPublicationGrant(stopped)));
    }

    [Theory]
    [InlineData(FileSandbox.Unverified)]
    [InlineData(FileSandbox.FullAccess)]
    [InlineData(FileSandbox.WorkspaceWrite)]
    public async Task Runner_ShouldRestoreReviewerWithoutDispatch_WhenTheSelectionChangesSandbox(FileSandbox changed)
    {
        using var fixture = new RunnerFixture { CodexDelivery = true, SandboxAfterReviewer = changed };
        var queued = await fixture.Add(new("alpha", "high", Reviewer.AutoReview));

        await fixture.Driver.Handle(queued.Id, default);

        var stopped = fixture.Runs.Get(queued.Id);
        Assert.Equal((Stage.Blocked, Reviewer.User, false, 0),
            (stopped.Stage, fixture.CurrentReviewer, stopped.ReviewerLocked, fixture.Turns));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(".")]
    [InlineData("other/checkout")]
    public async Task Connection_ShouldRejectUnverifiedCheckout_WhenThreadDirectoryIsAbsentOrRelative(string? cwd)
    {
        using var fixture = new RunnerFixture { CodexDelivery = true };
        var queued = await fixture.Add();
        var thread = JsonSerializer.SerializeToElement(new { id = fixture.Original, cwd });

        Assert.Throws<FlowException>(() => AppServer.Describe(thread, queued));
    }

    [Fact]
    public async Task AppServer_ShouldRequireAnExecutionConnection_WhenCalledWithoutPreflight()
    {
        using var fixture = new RunnerFixture { CodexDelivery = true };
        var run = (await fixture.Add()) with { Thread = fixture.Original };
        await using var server = new AppServer();

        await Assert.ThrowsAsync<FlowException>(() => server.Drive(run, "fixture", _ => Task.CompletedTask, () => false, default));
    }
}
