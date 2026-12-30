using StudioFlow.Application.Boards;
using StudioFlow.Application.Features;
using StudioFlow.Application.Features.PrepareCheckpoint;
using StudioFlow.Application.Features.ReadFeature;
using StudioFlow.Application.Features.RecordApproval;
using StudioFlow.Application.Features.SelectCases;
using StudioFlow.Application.Projects;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Features;

public sealed class CheckpointTests
{
    private readonly Pilot pilot = new();
    private RecordApproval Record => new(pilot, pilot, TimeProvider.System);
    private PrepareCheckpoint Prepare => new(pilot, pilot, pilot);

    [Fact]
    public async Task Approval_ShouldRejectSkippedSteps_WhenOnlyDocumentsExist()
    {
        await Assert.ThrowsAsync<FlowException>(() => Record.Handle(Pilot.Work, 10, new("3.2", "approved", [], []), default));
        await Assert.ThrowsAsync<FlowException>(() => Record.Handle(Pilot.Work, 10, new("1.3", "approved", [], [], ["1.1", "1.3"]), default));
        await Assert.ThrowsAsync<FlowException>(() => Record.Handle(Pilot.Work, 10, new("1.1", "", [], []), default));
        Assert.Null(pilot.Data.Pending);
        var record = await Record.Handle(Pilot.Work, 10, new("1.3", "Confirmed coverage", [], [], ["1.1", "1.2", "1.3"]), default);
        Assert.Equal(3, record.History.Length);
        Assert.Throws<FlowException>(() => (record with { History = [record.History[^1]] }).Validate("pilot", 10));
    }

    [Fact]
    public async Task Checkpoint_ShouldDistinguishLocalAndSharedState_WhenPublicationIsIncomplete()
    {
        var stages = Workflow.Steps.Take(6).Select(s => s.Number).ToArray();
        await Record.Handle(Pilot.Work, 10, new("2.3", "Test evidence", [], [], stages), default);
        await Assert.ThrowsAsync<FlowException>(() => Prepare.Handle(Pilot.Work, 10, [], default));
        Assert.Contains("publication pending", ReadFeature.Describe(10, pilot.Data, new(null, false)).Status);
        pilot.Feature = pilot.Feature with { Attachments = [new Attachment("PRD.md", "https://dev.azure.com/example/doc")] };
        await Prepare.Handle(Pilot.Work, 10, [], default);
        Assert.Contains("local commit pending", ReadFeature.Describe(10, pilot.Data, new(null, false)).Status);
        Assert.Contains("shared push pending", ReadFeature.Describe(10, pilot.Data, new("abc123", false)).Status);
        var view = ReadFeature.Describe(10, pilot.Data, pilot.Proof);
        Assert.Equal("3.1", view.Step.Number);
        Assert.True(view.Verified("2.3"));
        Assert.False(view.Verified("3.1"));
        pilot.Data.Documents["PRD.md"] = "different";
        Assert.True(ReadFeature.Describe(10, pilot.Data, pilot.Proof).Changed);
    }

    [Fact]
    public async Task Refinement_ShouldVerifyAzureScope_WhenStoryDraftIsNotShared()
    {
        pilot.Ready();
        pilot.Data.Documents.Remove(Workflow.StoryDraft);
        var previous = pilot.Data.Shared!;
        pilot.Data = pilot.Data with { Shared = previous with { History = previous.History[..Workflow.Index("4.2")], Stories = [] } };
        var approved = await Record.Handle(Pilot.Work, 10, new("4.2", "Reviewed", new() { [11] = "app" }, []), default);
        Assert.Equal("4.2", approved.Through);
        Assert.Equal(Digest.Story(pilot.Story), approved.Stories.Single().ScopeHash);
        Assert.DoesNotContain(approved.Artifacts, a => a.Name == Workflow.StoryDraft);

        var legacy = approved with { Artifacts = [.. approved.Artifacts, new(Workflow.StoryDraft, Digest.Of("old draft"), null)] };
        pilot.SavePending(Pilot.Work, legacy.Validate("pilot", 10));
        Assert.False(ReadFeature.Describe(10, pilot.Data, pilot.Proof).Changed);
        var unchanged = pilot.Story;
        pilot.Story = unchanged with { Criteria = "Changed criteria" };
        var error = await Assert.ThrowsAsync<FlowException>(() => Prepare.Handle(Pilot.Work, 10, [], default));
        Assert.Contains("current scope of story 11", error.Message);

        pilot.Story = unchanged;
        var prepared = await Prepare.Handle(Pilot.Work, 10, [], default);
        Assert.DoesNotContain(prepared.Artifacts, a => a.Name == Workflow.StoryDraft);
        Assert.Equal("app", prepared.RefinedTarget(11, Digest.Story(pilot.Story)));
    }

    [Theory]
    [InlineData("permission")]
    [InlineData("content")]
    [InlineData("link")]
    [InlineData("board")]
    public async Task CasePublication_ShouldKeepTheExistingId_WhenVerificationFails(string cause)
    {
        pilot.Ready();
        var draft = pilot.Data.Cases.Single();
        await Record.Handle(Pilot.Work, 10, new("5.1", "Reviewed", [], new() { ["find"] = draft.Fingerprint }), default);
        await Prepare.Handle(Pilot.Work, 10, new() { ["find"] = 15 }, default);
        await Record.Handle(Pilot.Work, 10, new("5.1", "Reconfirmed", [], []), default);
        pilot.CaseDenied = cause == "permission";
        pilot.CaseMatches = cause != "content";
        pilot.Unavailable = cause == "board";
        if (cause == "link")
        {
            pilot.Story = pilot.Story with { Tests = [] };
        }

        var issue = await Assert.ThrowsAsync<FlowException>(() => Prepare.Handle(Pilot.Work, 10, [], default));
        Assert.Contains("publication pending", issue.Message);
        var view = ReadFeature.Describe(10, pilot.Data, pilot.Proof);
        Assert.Contains("publication pending", view.Status);
        Assert.True(view.Decision(draft)?.VerificationPending);
        Assert.Equal(15, view.Decision(draft)?.PublishedId);
        Assert.False(pilot.Data.Shared!.PublicationPending);
        pilot.CaseDenied = pilot.Unavailable = false;
        pilot.CaseMatches = true;
        pilot.Story = pilot.Story with { Tests = [15] };
        await Assert.ThrowsAsync<FlowException>(() => Prepare.Handle(Pilot.Work, 10, new() { ["find"] = 777 }, default));
        var prepared = await Prepare.Handle(Pilot.Work, 10, [], default);
        Assert.False(prepared.PublicationPending);
        Assert.Equal(15, prepared.Cases.Single().PublishedId);
    }

    [Fact]
    public async Task CasePublication_ShouldStayPending_WhenALinkedCaseDiffers()
    {
        pilot.Ready();
        var draft = pilot.Data.Cases.Single();
        new SelectCases(pilot).Handle(Pilot.Work, 10, [draft.Fingerprint]);
        Assert.Null(pilot.Data.Pending);
        await Record.Handle(Pilot.Work, 10, new("5.1", "Reviewed", [], new() { ["find"] = draft.Fingerprint }), default);
        pilot.Story = pilot.Story with { Tests = [15, 777] };
        await Assert.ThrowsAsync<FlowException>(() => Prepare.Handle(Pilot.Work, 10, new() { ["find"] = 777 }, default));
        pilot.CaseMatches = false;
        await Assert.ThrowsAsync<FlowException>(() => Prepare.Handle(Pilot.Work, 10, new() { ["find"] = 15 }, default));
        Assert.True(pilot.Data.Pending!.PublicationPending);
        pilot.CaseMatches = true;
        await Prepare.Handle(Pilot.Work, 10, new() { ["find"] = 15 }, default);
        Assert.Equal(15, pilot.Data.Shared!.Cases.Single().PublishedId);
        pilot.Data.Cases[0] = draft with { Expected = "Changed" };
        var changed = ReadFeature.Describe(10, pilot.Data, pilot.Proof);
        Assert.Null(changed.Decision(pilot.Data.Cases[0]));
        Assert.Throws<FlowException>(() => new SelectCases(pilot).Handle(Pilot.Work, 10, [draft.Fingerprint]));
    }
}
