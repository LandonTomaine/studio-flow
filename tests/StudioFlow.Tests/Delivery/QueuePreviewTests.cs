using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Delivery.QueueStory;
using StudioFlow.Application.Features;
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

    [Theory]
    [InlineData("draft")]
    [InlineData("changed")]
    [InlineData("pending")]
    [InlineData("direct")]
    public async Task Queue_ShouldUseTheSelectedTicket_WhenQaIsOptionalOrTheTicketIsAlreadyDefinedInAzure(string situation)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var pilot = f.Pilot;
        var data = pilot.Data;
        var cp = data.Shared!;
        var draft = data.Cases.Single();
        var qa = new CaseDecision(draft.Key, draft.Fingerprint, "Discussed behavior", null);
        pilot.Data = situation switch
        {
            "pending" => data with { Pending = cp with { Cases = [qa] } },
            "changed" => data with { Shared = cp with { Cases = [qa with { PublishedId = 15 }] }, Cases = [] },
            "direct" => new(null, null, [], [], [], null),
            _ => data
        };
        var board = new BoardView(await pilot.Read(f.Project.Map.Scope, default));
        var preview = new WorkItemQueuePreview(f.Project, new ProjectMembership([f.Project], pilot), pilot);

        Assert.Null(preview.Reason(pilot.Story, board, board, pilot.Now));
        var manual = await f.Interactive.Handle(f.Project, 10, 11, 1, "app", default);
        Assert.Equal("app", manual.Draft!.Target);
        var run = await f.Add();

        Assert.Equal(11, run.Story);
        Assert.Equal(0, f.Writes.Moves);
        Assert.Empty(f.Writes.Comments);
    }

    [Theory]
    [InlineData("different repo")]
    [InlineData("changed document")]
    [InlineData("unapproved scope")]
    [InlineData("no criteria")]
    [InlineData("another project")]
    [InlineData("tag required")]
    public async Task Queue_ShouldRefuseConflictingScope_WhenUsingAReviewedOrExistingLinkedTicket(string reason)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var data = f.Pilot.Data;
        var pending = data.Shared!;
        switch (reason)
        {
            case "different repo":
                f.Pilot.Data = data with { Pending = pending with { Stories = [pending.Stories[0] with { Target = "api" }] } };
                break;
            case "changed document":
                data.Documents["PRD.md"] = "Scope changed";
                break;
            case "unapproved scope":
                f.Pilot.Data = data with { Shared = null, Pending = pending };
                break;
            default:
                f.Pilot.Data = new(null, null, [], [], [], null);
                if (reason == "no criteria")
                {
                    f.Pilot.Story = f.Pilot.Story with { Criteria = "<p>&nbsp;</p>" };
                }
                if (reason == "another project")
                {
                    f.OtherProjects = [f.Project with { Map = f.Project.Map with { Key = "other" } }];
                }
                if (reason == "tag required")
                {
                    f.Project = f.Project with { Map = f.Project.Map with { Scope = Pilot.Scope with { RequireProjectTag = true } } };
                }
                break;
        }

        await Assert.ThrowsAsync<FlowException>(() => f.Add());
        Assert.Empty(f.Runs.List());
        Assert.Equal(0, f.Writes.Moves);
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
