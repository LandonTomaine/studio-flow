using System.Text.Json;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Boards.ReadBoard;
using StudioFlow.Application.Projects.CheckReadiness;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Boards;

public sealed class TeamBoardTests
{
    [Theory]
    [InlineData("Build", "Active", true)]
    [InlineData("Validate", "Active", true)]
    [InlineData("Sign-off", "Active", true)]
    [InlineData("Sign Off", "Active", true)]
    [InlineData("Team Backlog", "Active", false)]
    [InlineData("Refinement", "Active", false)]
    [InlineData("Build", "New", false)]
    [InlineData("Active", "Active", false)]
    [InlineData("Done", "Closed", false)]
    [InlineData("", "Active", false)]
    public void CheckPosition_ShouldMatchColumnAndState_WhenCheckingEligibility(string column, string state, bool eligible)
    {
        var p = new Pilot();
        var item = p.Story with { Column = column, State = state };
        var result = CheckPosition.Evaluate(Pilot.Scope, 10, 11, new(Pilot.Board, item, p.Now), p.Now);
        Assert.Equal(eligible, result.Allowed);
    }

    [Fact]
    public void CheckPosition_ShouldRefuseWork_WhenMappingScopeOrFreshnessIsInvalid()
    {
        var p = new Pilot();
        var fresh = new Position(Pilot.Board, p.Story, p.Now);
        foreach (var pos in new[]
        {
            fresh with { Stale = true }, fresh with { Observed = p.Now.AddMinutes(-1) },
            fresh with { Story = p.Story with { Parent = 45 } }, fresh with { Story = p.Story with { Type = "Bug" } },
            fresh with { Story = p.Story with { Area = "elsewhere" } }, fresh with { Story = p.Story with { Iteration = "old" } },
            fresh with { Board = Pilot.Board with { Field = "" } },
            fresh with { Board = Pilot.Board with { Columns = [.. Pilot.Board.Columns, Pilot.Board.Columns[0]] } }
        })
        {
            Assert.False(CheckPosition.Evaluate(Pilot.Scope, 10, 11, pos, p.Now).Allowed);
        }

        Assert.False(CheckPosition.Evaluate(Pilot.Scope with { SignOffColumnId = null }, 10, 11,
            fresh with { Story = p.Story with { Column = "Sign Off" } }, p.Now).Allowed);
    }

    [Fact]
    public async Task ReadBoard_ShouldRetainDataWithoutAuthority_WhenAReadFails()
    {
        var p = new Pilot();
        var reader = new ReadBoard(p, TimeProvider.System);
        var good = await reader.Handle(Pilot.Work, false, default);
        p.Unavailable = true;
        var failed = await reader.Handle(Pilot.Work, true, default);
        Assert.False(failed.Connected);
        Assert.Equal("Stale data", failed.Status);
        Assert.Equal(good.Tickets, failed.Tickets);
        using var projects = new RunnerFixture();
        var result = await new CheckPosition(p, TimeProvider.System, projects, p).Handle(Pilot.Work, 10, 11, default);
        Assert.False(result.Allowed);
        Assert.Contains("Access denied", result.Message);
    }

    [Fact]
    public async Task CheckReadiness_ShouldExplainEachGap_WhenInputsAreMissing()
    {
        var p = new Pilot { CanValidate = false, WorkflowAvailable = false };
        var checker = new CheckReadiness(p);
        var check = await checker.Handle(Pilot.Work, "app", default);
        Assert.False(check.Ready);
        Assert.Contains("workflow.md", check.Message);
        Assert.Contains("node --test", check.Message);
        Assert.Contains("configured target", (await checker.Handle(Pilot.Work, "unknown", default)).Message);
    }

    [Fact]
    public void CaseReceipt_ShouldRejectSubstitution_WhenStoryOrContentDiffers()
    {
        var row = JsonSerializer.SerializeToElement(new
        {
            id = 15,
            fields = new Dictionary<string, string>
            {
                ["System.Title"] = "Search",
                ["System.TeamProject"] = "proof",
                ["System.WorkItemType"] = "Test Case",
                ["System.State"] = "Design",
                ["Microsoft.VSTS.TCM.Steps"] = "<steps><step><parameterizedString>Type a</parameterizedString><parameterizedString>One result</parameterizedString></step></steps>"
            },
            relations = new[] { new { rel = "Microsoft.VSTS.Common.TestedBy-Reverse", url = "https://dev.azure.com/example/_apis/wit/workItems/11" } }
        });
        var first = new Pilot().Data.Cases.Single();
        Assert.True(CaseReceipt.Matches(row, "proof", 15, first));
        Assert.False(CaseReceipt.Matches(row, "proof", 14, first));
        Assert.False(CaseReceipt.Matches(row, "proof", 15, first with { Expected = "Two results" }));
        Assert.False(CaseReceipt.Matches(row, "proof", 15, first with { StoryId = 12 }));
    }
}
