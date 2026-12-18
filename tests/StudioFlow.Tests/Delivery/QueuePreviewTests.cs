using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Delivery.QueueStory;
using StudioFlow.Application.Features.ReadFeature;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.CheckReadiness;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class QueuePreviewTests
{
    [Theory]
    [InlineData("<p><br></p>")]
    [InlineData("<div class='note'>&nbsp; &#160; &#8203;</div>")]
    [InlineData("<!-- draft only --><p><span title='a > b'></span></p>")]
    public async Task Standalone_ShouldRejectBothActions_WhenCriteriaRenderEmpty(string criteria)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var ticket = f.Pilot.Story = f.Pilot.Story with { Parent = null, Criteria = criteria };
        var preview = new WorkItemQueuePreview(f.Project, new ProjectMembership([f.Project], f.Pilot), f.Pilot);
        var board = new BoardView(await f.Pilot.Read(Pilot.Scope, default));

        var draft = await Assert.ThrowsAsync<FlowException>(() => f.Interactive.Handle(f.Project, null, 11, ticket.Rev, "app", default));
        var queue = await Assert.ThrowsAsync<FlowException>(() => f.Queue.Handle(f.Project, null, 11, "app", default, ticket.Rev));

        Assert.Contains("acceptance criteria", draft.Message);
        Assert.Equal(draft.Message, queue.Message);
        Assert.Equal(queue.Message, preview.Reason(ticket, board, board, f.GetUtcNow()));
        Assert.Empty(f.Runs.List());
    }

    [Theory]
    [InlineData("<p>Results take &lt; 2 seconds.</p>")]
    [InlineData("When x < 3, show 0.")]
    public async Task Standalone_ShouldAllowBothActions_WhenCriteriaContainText(string criteria)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        f.Pilot.Story = f.Pilot.Story with { Parent = null, Criteria = criteria };

        var draft = await f.Interactive.Handle(f.Project, null, 11, 1, "app", default);
        var queue = await f.Queue.Handle(f.Project, null, 11, "app", default, 1);

        Assert.Equal((11, 11), (draft.Draft!.Story, queue.Story));
    }

    [Fact]
    public async Task QueuePreview_ShouldAgreeWithQueue_WhenReviewedScopeChanges()
    {
        using var fixture = new RunnerFixture();
        var pilot = fixture.Pilot;
        var project = fixture.Project;
        var preview = new WorkItemQueuePreview(project, new ProjectMembership([project], pilot), pilot);
        var authority = new AuthorizeStory(new CheckPosition(pilot, fixture, fixture, pilot),
            new CheckReadiness(pilot), new ReadFeature(pilot));

        async Task<string?> Preview()
        {
            var board = new BoardView(await pilot.Read(project.Map.Scope, default));
            return preview.Reason(pilot.Story, board, board, pilot.Now);
        }

        Assert.Null(await Preview());
        Assert.Equal("app", (await authority.Verify(project, pilot.Feature.Id, pilot.Story.Id, "app", default)).Target.Name);
        pilot.Story = pilot.Story with { Criteria = "Changed since refinement" };
        var denial = await Assert.ThrowsAsync<FlowException>(() =>
            authority.Verify(project, pilot.Feature.Id, pilot.Story.Id, "app", default));
        Assert.Equal(denial.Message, await Preview());
    }

    [Fact]
    public async Task Queue_ShouldRequireFreshGitProof_WhenCachedPreviewAllowsTheTicket()
    {
        using var fixture = new RunnerFixture();
        var pilot = fixture.Pilot;
        var project = fixture.Project;
        var preview = new WorkItemQueuePreview(project, new ProjectMembership([project], pilot), pilot);
        var board = new BoardView(await pilot.Read(project.Map.Scope, default));
        Assert.Null(preview.Reason(pilot.Story, board, board, pilot.Now));

        pilot.Proof = new(null, false);
        await Assert.ThrowsAsync<FlowException>(() => fixture.Add());
    }
}
