using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.ShowDelivery;
using StudioFlow.Application.Features;
using StudioFlow.Application.Features.ReadFeature;
using StudioFlow.Application.Projects;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class MultiStoryTests
{
    [Theory]
    [InlineData(DeliveryReport.WaitingReview, "1 in review")]
    [InlineData(DeliveryReport.WaitingBoth, "1 in review")]
    [InlineData(DeliveryReport.WaitingChecks, "1 awaiting checks")]
    [InlineData(DeliveryReport.WaitingPublish, "1 PR to open")]
    public async Task FeatureStatus_ShouldSeparateWaitsFromBlockers_WhenASiblingIsReady(DeliveryReport report, string expected)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        f.RunTest = (run, send) => send(new("Delivery report", report.ToString(), f.Runs.Get(run.Id).ActiveTurn));
        var ticket = await f.Add();
        await f.Deliver(ticket.Id);
        var wait = f.Runs.Get(ticket.Id);
        var view = await new ReadFeature(f.Pilot).Handle(f.Project, 10, default);
        var board = new BoardView(await f.Pilot.Read(Pilot.Scope, default));
        var first = new QueueOption(f.Pilot.Story, "app", false, wait.Status, wait);
        var blocked = wait with { Story = 12, Blocker = Blocker.Access, Message = "Permission denied" };
        var second = new QueueOption(f.Pilot.Story with { Id = 12 }, "app", false, blocked.Status, blocked);
        var ready = new QueueOption(f.Pilot.Story with { Id = 13 }, "app", true, "Ready", null);

        var status = ShowDelivery.Status(view, [first, second, ready], board);

        Assert.Equal($"1 needs attention · 1 ready to queue · {expected}", status);
    }

    [Fact]
    public async Task FeatureStatus_ShouldExcludeMergedWorkFromFreshQueueTotals_WhenTheTicketIsStillInBuild()
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var run = await f.Add();
        f.Runs.Update(run.Id, r => r with
        {
            Stage = Stage.Closed,
            Pr = new("app", 6, "Find a book", "completed", "https://example.invalid/pr/6"),
            Linked = true
        });
        var view = await new ReadFeature(f.Pilot).Handle(f.Project, 10, default);
        var board = new BoardView(await f.Pilot.Read(Pilot.Scope, default));
        var delivery = new ShowDelivery(f.Runs, new(f.Pilot), f, f, f.Pilot);

        var option = Assert.Single(await delivery.Handle(f.Project, view, board, default));
        var sibling = new QueueOption(f.Pilot.Story with { Id = 12 }, "app", true, "Ready", null);

        Assert.True(option.Allowed);
        Assert.Equal("1 merged", ShowDelivery.Status(view, [option], board));
        Assert.Equal("1 ready to queue · 1 merged", ShowDelivery.Status(view, [option, sibling], board));
    }

    [Fact]
    public async Task FeatureStatus_ShouldKeepSiblingsVisible_WhenAStoryWaitsForReview()
    {
        using var f = new RunnerFixture();
        var run = await f.Add();
        await f.Deliver(run.Id);
        var watched = f.Runs.Get(run.Id);
        var view = await new ReadFeature(f.Pilot).Handle(Pilot.Work, 10, default);
        var board = new BoardView(await f.Pilot.Read(Pilot.Scope, default));
        var first = new QueueOption(f.Pilot.Story, "app", false, watched.Status, watched);
        var sibling = new QueueOption(f.Pilot.Story with { Id = 12 }, "app", true, "Ready", null);
        var pending = ShowDelivery.Status(view, [first, sibling], board);
        Assert.Contains("1 ready to queue", pending);
        Assert.Contains("1 in review", pending);
        var second = run with { Id = Guid.NewGuid(), Story = 12, Stage = Stage.Driving, AwaitingPermission = true };
        var attention = ShowDelivery.Status(view, [first, sibling with { Existing = second, Allowed = false }], board);
        Assert.Contains("1 needs attention", attention);
        Assert.Contains("1 in review", attention);
        Assert.DoesNotContain("ready to queue", attention);
        var inReview = ShowDelivery.Status(view, [first, sibling with { Existing = watched with { Story = 12 }, Allowed = false }], board);
        Assert.Equal("2 in review", inReview);
    }

    [Fact]
    public async Task Handoff_ShouldRejectCompletion_WhenARunIsStaleOrInProgress()
    {
        using var f = new RunnerFixture();
        var run = await f.Add();
        await f.Deliver(run.Id);
        var watched = f.Runs.Get(run.Id);
        Assert.False(watched.VerifiedHandoff);
        watched = watched with
        {
            Checks = new(f.Revision, true, true, "https://example.com/demo", [new(42, 45, 1, f.Revision, CheckState.Passed)]),
            Handoff = new(f.Revision, "Validate", 2, f.GetUtcNow())
        };
        f.Pilot.Story = f.Pilot.Story with { Column = "Validate", PullRequests = [watched.Pr!] };
        var board = new BoardView(await f.Pilot.Read(Pilot.Scope, default));
        var stories = f.Pilot.Data.Shared!.Stories;
        foreach (var state in new[]
        {
            watched with { PollError = "Read failed" }, watched with { Hold = Hold.Paused },
            watched with { Dispatch = Guid.NewGuid() }, watched with { ActiveTurn = "pending" },
            watched with { AwaitingPermission = true }
        })
        {
            Assert.Throws<FlowException>(() => DeliveryReceipt.ForHandoff(Pilot.Work, 10, board, stories, [], [state]));
        }

        Assert.Single(DeliveryReceipt.ForHandoff(Pilot.Work, 10, board, stories, [], [watched]));
    }
}
