using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Features;
using StudioFlow.Application.Features.PrepareCheckpoint;
using StudioFlow.Application.Features.RecordApproval;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Storage;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Features;

public sealed class HandoffProofTests
{
    [Theory]
    [InlineData("pending")]
    [InlineData("failed")]
    [InlineData("withdrawn")]
    [InlineData("edited")]
    [InlineData("returned")]
    [InlineData("stale")]
    public async Task Approval_ShouldRecheckHandoff_WhenThePrRevisionHasNotChanged(string change)
    {
        using var f = new RunnerFixture();
        var run = await f.Add();
        await f.Deliver(run.Id);
        f.Page = f.Current();
        f.Advance();
        await f.Watch.Poll(default);
        var ready = f.Runs.Get(run.Id);
        f.Pilot.Story = f.Pilot.Story with { PullRequests = [ready.Pr!] };
        var verify = new VerifyHandoff(f.Pilot, f, f.Runs, f);
        var approve = new RecordApproval(f.Pilot, f.Pilot, f, f.Runs, verify);
        var prepare = new PrepareCheckpoint(f.Pilot, f.Pilot, f.Pilot, verify);
        Task<Checkpoint> Record() => approve.Handle(Pilot.Work, 10,
            new("5.3", "Review decision", [], [], ["5.2", "5.3"]), default);
        void Change(bool enabled)
        {
            f.Pilot.Stale = enabled && change == "stale";
            f.Pilot.Story = f.Pilot.Story with { Column = enabled && change == "returned" ? "Build" : "Validate" };
            f.Page = enabled ? change switch
            {
                "pending" => f.Current(CheckState.Pending),
                "failed" => f.Current(CheckState.Failed),
                "withdrawn" => f.Current(reviewed: false),
                "edited" => f.Current(demo: "https://example.org/different"),
                _ => f.Current()
            } : f.Current();
        }
        Change(true);
        await Assert.ThrowsAsync<FlowException>(Record);
        Assert.Null(f.Pilot.Data.Pending);
        Change(false);
        await Record();
        Change(true);
        await Assert.ThrowsAsync<FlowException>(() => prepare.Handle(Pilot.Work, 10, [], default));
        Change(false);
        var shared = await prepare.Handle(Pilot.Work, 10, [], default);
        Assert.NotNull(Assert.Single(shared.Deliveries).Review);
        using var second = new RunnerFixture();
        var next = new RecordApproval(f.Pilot, f.Pilot, f, second.Runs, new(f.Pilot, f, second.Runs, f));
        Task<Checkpoint> Final() => next.Handle(Pilot.Work, 10, new("5.4", "Hand off", [], []), default);
        Change(true);
        await Assert.ThrowsAsync<FlowException>(Final);
        Change(false);
        Assert.Equal("5.4", (await Final()).Through);
        Assert.Equal(2, f.Turns);
        Assert.Equal(1, f.Writes.Moves);
    }

    [Fact]
    public async Task Handoff_ShouldExcludePrivateRunState_WhenSharingCurrentTestedPrEvidence()
    {
        using var f = new RunnerFixture();
        var approve = new RecordApproval(f.Pilot, f.Pilot, f, f.Runs);
        var prepare = new PrepareCheckpoint(f.Pilot, f.Pilot, f.Pilot);
        var decision = new ApprovalRequest("5.4", "Reviewed open handoff", [], [], ["5.2", "5.3", "5.4"]);
        Task<Checkpoint> Record() => approve.Handle(Pilot.Work, 10, decision, default);
        await Assert.ThrowsAsync<FlowException>(Record);
        var request = await f.ExistingV1();
        await f.Driver.Handle(request.Id, default);
        var run = f.Runs.Get(request.Id);
        var pr = run.Pr!;
        await Assert.ThrowsAsync<FlowException>(Record);
        f.Pilot.Story = f.Pilot.Story with { PullRequests = [pr with { Revision = new string('f', 40) }] };
        await Assert.ThrowsAsync<FlowException>(Record);
        f.Pilot.Story = f.Pilot.Story with { PullRequests = [pr] };
        var approval = await Record();
        Assert.Equal(f.Revision, Assert.Single(approval.Deliveries).Revision);
        Assert.Throws<FlowException>(() => (approval with { Deliveries = [] }).Validate("pilot", 10));
        f.Pilot.Story = f.Pilot.Story with { PullRequests = [pr with { Status = "abandoned" }] };
        await Assert.ThrowsAsync<FlowException>(() => prepare.Handle(Pilot.Work, 10, [], default));
        f.Pilot.Story = f.Pilot.Story with { PullRequests = [pr] };
        var handoff = await prepare.Handle(Pilot.Work, 10, [], default);
        var file = JsonSerializer.Serialize(handoff, LocalFiles.Json);
        Assert.DoesNotContain(run.Thread!.Value.ToString("D"), file);
        Assert.DoesNotContain(run.Id.ToString("N"), file);
        Assert.DoesNotContain("worktree", file, StringComparison.OrdinalIgnoreCase);
        var restored = JsonSerializer.Deserialize<Checkpoint>(file, LocalFiles.Json)!.Validate("pilot", 10);
        Assert.Equal(123, Assert.Single(restored.Deliveries).PullRequest);
        Assert.Equal("5.4", restored.Through);
    }
}
