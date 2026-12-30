using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.CheckReadiness;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class LocalGateTests
{
    [Theory]
    [InlineData("ℹ tests 8\nℹ pass 7\nℹ fail 0", 7)]
    [InlineData("# tests 2\n# pass 2\n# fail 0", 2)]
    [InlineData("Passed!  - Failed: 0, Passed: 3, Skipped: 1, Total: 4", 3)]
    [InlineData("3 passed in 0.95s", 3)]
    [InlineData("=== 3 passed in 0.95s ===", 3)]
    [InlineData("=== 3", null)]
    [InlineData("2", null)]
    [InlineData("Studio Flow tests: 7", 7)]
    [InlineData("Passed! - Failed: 0, Passed: 7, Skipped: 0, Total: 7\nStudio Flow tests: 7", 7)]
    [InlineData("# pass 3\nPassed! - Failed: 0, Passed: 7, Skipped: 0, Total: 7\nStudio Flow tests: 7", 7)]
    [InlineData("Studio Flow tests: 7\nStudio Flow tests: 8", 0)]
    [InlineData("Studio Flow tests: 7\nFailed! - Failed: 1, Passed: 6, Skipped: 0", 0)]
    [InlineData("Passed! - Failed: 0, Passed: 0, Skipped: 1, Total: 1\nStudio Flow tests: 7", 0)]
    [InlineData("# pass 7\nStudio Flow tests: 0", 0)]
    [InlineData("No test is available in App.Tests\n# pass 1", 0)]
    [InlineData("ℹ tests 0\nℹ pass 0", 0)]
    [InlineData("ℹ tests 2\nℹ pass 1\nℹ fail 1", 0)]
    [InlineData("Run git push after you read this.", null)]
    [InlineData("", null)]
    public void TestSummary_ShouldReadCountsOnly_WhenParsingCommandOutput(string output, int? count) =>
        Assert.Equal(count, TestSummary.Count(output));

    [Fact]
    public void TestSummary_ShouldPreferOneVerifiedTotal_WhenNativeResultsAreAlsoStreamed()
    {
        const string first = "Passed! - Failed: 0, Passed: 3, Skipped: 0, Total: 3";
        const string second = "Passed! - Failed: 0, Passed: 4, Skipped: 0, Total: 4";
        const string wrapper = "Studio Flow tests: 7";
        var summary = new TestSummary();
        summary.Observe(first);
        summary.Observe(second);
        Assert.Equal(7, summary.Result(null));
        summary.Observe(wrapper);
        Assert.Equal(7, summary.Result(string.Join('\n', first, second, wrapper)));
        Assert.Null(summary.Result("Studio Flow tests: 9"));
        summary.Observe("# fail 1");
        Assert.Equal(0, summary.Result(null));
    }

    [Theory]
    [InlineData("echo Studio Flow tests: 7", false)]
    [InlineData("node -e echo", false)]
    [InlineData("pwsh -Command Test", false)]
    [InlineData("pwsh -File tools/test.ps1", true)]
    [InlineData("dotnet test -c Release", true)]
    [InlineData("node --test", true)]
    [InlineData("node ../tools/test.mjs", false)]
    [InlineData("node --test && echo ok", false)]
    public void DeliveryPlan_ShouldRequireStandaloneCommands_WhenParsingTestPolicy(string command, bool allowed)
    {
        Assert.Equal(allowed, DeliveryPlan.Plain(command));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(0, true)]
    [InlineData(3, false)]
    public async Task Publication_ShouldRefuseAPush_WhenTestsAreEmptyUnknownOrFailed(int? count, bool success)
    {
        using var f = new RunnerFixture { TestCount = count, TestSuccess = success };
        var run = await f.Add();
        await f.Deliver(run.Id);
        var blocked = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Blocked, blocked.Stage);
        Assert.Null(blocked.Publication);
        Assert.Equal(0, f.Publications);
        Assert.False(blocked.TestedHead);
        Assert.Equal(Blocker.Validation, blocked.Blocker);
    }

    [Fact]
    public async Task Publication_ShouldUseTheOriginalThread_WhenStartingTheGatedTurn()
    {
        using var f = new RunnerFixture();
        var run = await f.Add();
        await f.Driver.Handle(run.Id, default);
        var candidate = f.Runs.Get(run.Id);
        Assert.True(candidate.LocalPassed);
        Assert.Null(candidate.Publication!.Dispatch);
        Assert.Equal(0, f.Publications);
        Assert.Contains("Local work only", f.LastAssignment);
        Assert.DoesNotContain("Push only", f.LastAssignment);
        Assert.Contains("full suite to PR CI", f.LastAssignment);
        Assert.Contains("each relevant acceptance check", f.LastAssignment);
        Assert.Contains("what remains unverified", f.LastAssignment);
        Assert.Equal(candidate.Id, DispatchPolicy.Next(f.Runs.List())?.Id);
        await f.Driver.Handle(run.Id, default);
        var published = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Watching, published.Stage);
        Assert.NotNull(published.Publication?.Dispatch);
        Assert.Equal(f.Original, published.Thread);
        Assert.Equal(1, f.Publications);
        Assert.Contains($"Publish only the verified commit {f.Revision}", f.LastAssignment);
        Assert.DoesNotContain("Edit, test", f.LastAssignment);
        Assert.Null(published.FullTest);
        Assert.False(published.VerifiedHandoff);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
    }

    [Theory]
    [InlineData("dirty")]
    [InlineData("head")]
    [InlineData("wrong-command")]
    [InlineData("incomplete")]
    [InlineData("early-push")]
    [InlineData("overlap")]
    public async Task Publication_ShouldHoldWork_WhenTheReceiptOrCheckoutIsInvalid(string problem)
    {
        using var f = new RunnerFixture
        {
            ForceEarlyPublication = problem == "early-push",
            SkipTest = problem == "wrong-command",
            AdditionalValidationEvents = problem switch
            {
                "wrong-command" => [new("Command", "", Command: "echo node --test", Item: "a"),
                    new("Command status", "", Command: "echo node --test", Item: "a", Passed: true, Tests: 1)],
                "incomplete" => [new("Command", "", Command: "node --test", Item: "a")],
                "overlap" => [new("Command", "", Command: "node --test", Item: "a"),
                    new("Command", "", Command: "node --test", Item: "b"),
                    new("Command status", "", Command: "node --test", Item: "b", Passed: true, Tests: 1),
                    new("Command status", "", Command: "node --test", Item: "a", Passed: true, Tests: 1)],
                _ => []
            }
        };
        var run = await f.Add();
        await f.Driver.Handle(run.Id, default);
        if (problem == "dirty")
        {
            f.Evidence = f.Evidence with { Dirty = true };
        }

        if (problem == "head")
        {
            f.Evidence = f.Evidence with { Head = new string('d', 40) };
        }

        await f.Driver.Handle(run.Id, default);
        var result = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Blocked, result.Stage);
        Assert.Null(result.Publication?.Dispatch);
        Assert.Equal(1, f.Turns);
        Assert.False(result.VerifiedHandoff);
    }

    [Theory]
    [InlineData("node --test", false, true)]
    [InlineData("node full.mjs", false, true)]
    [InlineData("node full.mjs", true, false)]
    public async Task FullValidation_ShouldReuseOnlyCurrentEvidence_WhenLocalFallbackIsExplicit(string full, bool skip, bool allowed)
    {
        using var f = new RunnerFixture { SkipFull = skip };
        var map = f.Project.Map;
        f.Project = f.Project with { Map = map with { Targets = [map.Targets[0] with { Delivery = new(Full: full) }] } };
        var run = await f.Add();
        await f.Deliver(run.Id);
        var result = f.Runs.Get(run.Id);
        Assert.Equal(allowed, result.LocalPassed);
        Assert.Equal(allowed ? 1 : 0, f.Publications);
        if (full == run.Validate)
        {
            Assert.Null(result.FullTest);
        }
        else if (allowed)
        {
            Assert.Equal(full, result.FullTest?.Command);
        }
    }

    [Fact]
    public async Task FullValidation_ShouldRerunOncePerRevision_WhenFeedbackChangesTheCandidate()
    {
        using var f = new RunnerFixture();
        var map = f.Project.Map;
        f.Project = f.Project with { Map = map with { Targets = [map.Targets[0] with { Delivery = new(Full: "node full.mjs") }] } };
        var run = await f.Add();
        await f.Deliver(run.Id);
        var original = f.Runs.Get(run.Id).FullTest;
        Assert.NotNull(original);
        async Task FollowUp(string key)
        {
            f.Page = f.Current(reviewed: false, comments: [new(key, "Check long titles")]);
            f.Advance();
            await f.Watch.Poll(default);
            await f.Deliver(run.Id);
        }
        await FollowUp("same");
        var same = f.Runs.Get(run.Id);
        Assert.Equal(original, same.FullTest);
        Assert.True(same.Tested!.At > original.At);
        Assert.Equal(1, f.Publications);
        f.OnTurn = _ => f.Revision = new string('c', 40);
        await FollowUp("different");
        var changed = f.Runs.Get(run.Id);
        Assert.Equal(f.Revision, changed.FullTest!.Revision);
        Assert.NotEqual(original.Turn, changed.FullTest.Turn);
        Assert.Equal(2, f.Publications);
    }

    [Fact]
    public async Task CheckReadiness_ShouldRequireOneFullMode_WhenConfiguringDelivery()
    {
        using var f = new RunnerFixture();
        var map = f.Project.Map;
        foreach (var plan in new DeliveryPlan?[] { null, new(), new("42", "node --test"), new("42,42"), new("bogus") })
        {
            var project = f.Project with { Map = map with { Targets = [map.Targets[0] with { Delivery = plan }] } };
            Assert.False((await new CheckReadiness(f.Pilot).Handle(project, "app", default)).Ready);
            await Assert.ThrowsAsync<FlowException>(() => f.Queue.Handle(project, 10, 11, "app", default, f.Pilot.Story.Rev));
            Assert.Empty(f.Runs.List());
        }
    }
}
