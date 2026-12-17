using StudioFlow.Application.Features;
using StudioFlow.Application.Features.ReadFeature;

namespace StudioFlow.Tests.Features;

public sealed class FeatureLocalDraftTests
{
    [Fact]
    public void Feature_ShouldShowLatestLocalDraftWithoutVerifyingIt_WhenSharedIntakeIsPending()
    {
        var checkpoint = Checkpoint.Start("trial", 764) with
        {
            History = [new Approval("1.1", "Intake confirmed", DateTimeOffset.UnixEpoch)]
        };
        var files = new FeatureFiles(checkpoint, null,
            new() { ["PRD.md"] = "# Requirements", ["TDD.md"] = "# Draft design" }, [], [], null);
        var view = ReadFeature.Describe(764, files, new GitProof(null, false));

        Assert.Equal("3.1", view.LocalDraftReview?.Number);
        Assert.Equal("1.1", view.Step.Number);
        Assert.Null(view.VerifiedThrough);
        Assert.False(view.ApprovedStory(12, "app", "hash"));
    }

    [Fact]
    public void Feature_ShouldKeepSharedStep_WhenAnEarlierDraftRemains()
    {
        var checkpoint = Checkpoint.Start("trial", 764) with
        {
            History = [new Approval("3.2", "Design shared", DateTimeOffset.UnixEpoch)]
        };
        var files = new FeatureFiles(checkpoint, null, new() { ["TDD.md"] = "# Design" }, [], [], null);
        var view = ReadFeature.Describe(764, files, new GitProof("rev", true));

        Assert.Equal("4.1", view.Step.Number);
        Assert.Null(view.LocalDraftReview);
        Assert.True(view.Verified("3.2"));
    }

    [Theory]
    [InlineData("Resume at 5.1: Review Test Plans coverage for Story 765.", "5.1")]
    [InlineData("Resume at 2.2: Old reminder.", null)]
    [InlineData("Review Test Plans coverage at 5.1.", null)]
    [InlineData("Resume at 99: Not a workflow step.", null)]
    [InlineData("Resume at 5.1:", null)]
    public void Feature_ShouldShowOnlyAValidForwardResumeStep_WhenLocalActivityIsSaved(string note, string? expected)
    {
        var checkpoint = Checkpoint.Start("trial", 764) with
        {
            History = [new Approval("2.2", "Scope confirmed", DateTimeOffset.UnixEpoch)]
        };
        var files = new FeatureFiles(checkpoint, null, new(), [], [], note);
        var view = ReadFeature.Describe(764, files, new GitProof("rev", true));

        Assert.Equal(expected, view.LocalResume?.Number);
        Assert.Equal("2.3", view.Step.Number);
        Assert.Equal("2.2", view.VerifiedThrough);
        Assert.False(view.ApprovedStory(765, "app", "hash"));
    }
}
