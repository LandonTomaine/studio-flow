using StudioFlow.Application.Boards;
using StudioFlow.Application.Projects;

namespace StudioFlow.Tests.Boards;

public sealed class WorkItemFilterTests
{
    [Theory]
    [InlineData("Closed", "Build", true)]
    [InlineData("Done", null, true)]
    [InlineData("Removed", null, true)]
    [InlineData("Custom", "Shipped", true)]
    [InlineData("Resolved", "Validate", false)]
    [InlineData("Active", "Sign Off", false)]
    [InlineData("Active", null, false)]
    public void Status_ShouldKeepUnfinishedWorkOpen_WhenFilteringAzureItems(string state, string? column, bool closed)
    {
        var ticket = new Ticket(1, 1, "User Story", "One", state, column, "App", "App", null, [], [], []);
        Assert.Equal(closed, WorkItemFilters.Closed(ticket, Team));
    }

    [Theory]
    [InlineData("app\\api", "Sprint 2", "App\\Api", "Sprint 2")]
    [InlineData("App", "*", "App", "*")]
    [InlineData("Other team", "Unlisted", "App", "Sprint 1")]
    public void Browse_ShouldKeepTheRegisteredScope_WhenASelectedFilterIsNotAssignedToTheTeam(
        string area, string iteration, string wantedArea, string wantedIteration)
    {
        var scope = new Scope("org", "App", "App Team", "Stories", "App", "Sprint 1", Guid.NewGuid());
        var view = WorkItemFilters.Browse(scope, Team, area, iteration);
        Assert.Equal(wantedArea, view.Area);
        Assert.Equal(wantedIteration, view.Iteration);
        Assert.Equal(scope, view with { Area = scope.Area, Iteration = scope.Iteration });
        Assert.Equal("App", scope.Area);
        Assert.Equal("Sprint 1", scope.Iteration);
    }

    private static BoardDefinition Team => new(Guid.NewGuid(), "field",
        [new(Guid.NewGuid(), "Shipped", "Custom") { IsTerminal = true }], "App", false, "Sprint 1", null)
    {
        TeamAreas = ["App", "App\\Api"],
        TeamIterations = ["Sprint 1", "Sprint 2"]
    };
}
