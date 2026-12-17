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
