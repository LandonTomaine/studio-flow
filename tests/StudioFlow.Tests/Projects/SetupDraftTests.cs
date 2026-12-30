using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;
using StudioFlow.Infrastructure.Codex;

namespace StudioFlow.Tests.Projects;

public sealed partial class BootstrapTests
{
    [Fact]
    public async Task Setup_ShouldUseOnlyTheVerifiedFolderAndExactInvocation_WhenPreparingADraftLink()
    {
        var draft = await Prepare();
        var before = sessions.Current();
        var calls = peer.Calls.Count;
        var link = NativeCodex.DraftLink(draft.Folder, draft.Invocation);
        Assert.Equal($"codex://new?path={Uri.EscapeDataString(peer.Folder)}&prompt=" +
            Uri.EscapeDataString($"$studio-flow:bootstrap-project \"{draft.Reference}\""), link);
        Assert.Equal(before, sessions.Current());
        Assert.Equal(draft, before?.Draft);
        Assert.Equal(calls, peer.Calls.Count);
        Assert.Empty(peer.Links);
        Assert.Empty(projects.List());
        Assert.Empty(reads.Urls);
        ReadOnlyCalls();
    }

    [Fact]
    public void Setup_ShouldEscapeBothValuesOnce_WhenPathsContainReservedCharacters()
    {
        var folder = Directory.CreateDirectory(Path.Join(scratch.Folder, "Studio Flow + A&B #2 %20 café")).FullName;
        const string prompt = @"$studio-flow:bootstrap-project ""C:\Local Files\A+B & #1\100%\draft.json""";
        var link = NativeCodex.DraftLink(folder, prompt);
        Assert.NotNull(link);
        Assert.EndsWith("Studio%20Flow%20%2B%20A%26B%20%232%20%2520%20caf%C3%A9&prompt=" +
            "%24studio-flow%3Abootstrap-project%20%22C%3A%5CLocal%20Files%5CA%2BB%20%26%20%231%5C100%25%5Cdraft.json%22", link);
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("%3A%5C", link.Split('&')[0]);
        }
    }

    [Fact]
    public void Setup_ShouldNotLaunchAnUnscopedChat_WhenTheFolderIsMissingOrRelative()
    {
        Assert.Null(NativeCodex.DraftLink(null, "$workflow"));
        Assert.Null(NativeCodex.DraftLink(".", "$workflow"));
        Assert.Null(NativeCodex.DraftLink(Path.Join(scratch.Folder, "missing"), "$workflow"));
        Assert.Null(NativeCodex.DraftLink(scratch.Folder, ""));
    }

    [Fact]
    public async Task Setup_ShouldWithholdTheDraft_WhenTheSavedFolderIsAnotherExistingDirectory()
    {
        var draft = await Prepare();
        var changed = sessions.Current()! with { Draft = draft with { Folder = scratch.Folder } };
        sessions.Save(changed);
        var result = await OpenSetup().Handle(SetupAction.Check, default);
        Assert.Equal(SetupState.WrongSession, result.State);
        Assert.Null(result.Draft);
        Assert.Equal(changed, sessions.Current());
        Assert.Empty(peer.Links);
        ReadOnlyCalls();
    }

    [Fact]
    public async Task Setup_ShouldKeepTheReferenceWithoutOpeningOrRegistering_WhenWorkHistoryIsUnavailable()
    {
        var draft = await Prepare();
        var original = sessions.Current()!;
        peer.Sent(draft.Invocation);
        peer.ThreadUnavailable = true;
        var error = await Assert.ThrowsAsync<FlowException>(() => setup.Link(peer.Thread, draft.Id, default));
        Assert.Contains("original setup conversation", error.Message);
        var read = Assert.Single(peer.Calls, c => c.Method == "thread/read");
        Assert.Equal(peer.Thread, read.Parameters.GetProperty("threadId").GetGuid());
        Assert.DoesNotContain(peer.Calls, c => c.Method == "thread/turns/list");
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, choice, default));
        Assert.Equal(draft, (await OpenSetup().Handle(SetupAction.Resume, default)).Draft);
        Assert.Equal(original, sessions.Current());
        Assert.Empty(peer.Links);
        Assert.Empty(reads.Urls);
        Assert.Empty(projects.List());
        ReadOnlyCalls();
    }

    [Theory]
    [InlineData("unreadable")]
    [InlineData("missing")]
    [InlineData("missing-items")]
    [InlineData("in-progress")]
    public async Task Setup_ShouldLinkOnceInTheSameChat_WhenTheFirstTurnAppearsLate(string problem)
    {
        var draft = await Prepare();
        peer.Sent(draft.Invocation);
        var original = peer.Thread;
        var content = File.ReadAllBytes(draft.Reference);
        peer.Lag = problem == "unreadable";
        peer.Missing = problem == "missing";
        peer.ItemsMissing = problem == "missing-items";
        peer.CompleteTurn = problem != "in-progress";
        await Assert.ThrowsAsync<FlowException>(() => setup.Link(original, draft.Id, default));
        var waiting = sessions.Current()!;
        Assert.Equal(Guid.Empty, waiting.Thread);
        Assert.Equal(original, waiting.PendingThread);
        Assert.Null(waiting.Turn);
        Assert.Null(waiting.Review);
        Assert.Equal(content, File.ReadAllBytes(draft.Reference));
        var again = OpenSetup();
        await Assert.ThrowsAsync<FlowException>(() => again.Propose(original, choice, default));
        await Assert.ThrowsAsync<FlowException>(() => again.Link(Guid.NewGuid(), draft.Id, default));
        var recheck = await again.Handle(SetupAction.Start, default);
        Assert.Equal(SetupState.Pending, recheck.State);
        Assert.Null(recheck.Draft);
        Assert.Equal(draft, sessions.Current()!.Draft);
        await again.Handle(SetupAction.Resume, default);
        Assert.Empty(peer.Links);
        Assert.Empty(reads.Urls);
        Assert.Empty(projects.List());

        peer.Lag = false;
        peer.Missing = false;
        peer.ItemsMissing = false;
        peer.CompleteTurn = true;
        await again.Link(original, draft.Id, default);
        var linked = sessions.Current()!;
        Assert.Equal(original, linked.Thread);
        Assert.Equal(peer.Turn, linked.Turn);
        Assert.Null(linked.PendingThread);
        await again.Link(original, draft.Id, default);
        Assert.Equal(linked, sessions.Current());
        await Assert.ThrowsAsync<FlowException>(() => again.Link(Guid.NewGuid(), draft.Id, default));
        await again.Propose(original, choice, default);
        var review = sessions.Current()!.Review;
        Assert.NotNull(review);
        await again.Link(original, draft.Id, default);
        Assert.Equal(review.Id, sessions.Current()!.Review!.Id);
        await Assert.ThrowsAsync<FlowException>(() => again.Link(Guid.NewGuid(), draft.Id, default));
        Assert.Empty(projects.List());
        Assert.Empty(peer.Links);
        ReadOnlyCalls();
    }

    [Theory]
    [InlineData("wrong-user")]
    [InlineData("wrong-folder")]
    [InlineData("other-thread")]
    [InlineData("old-chat")]
    [InlineData("fork")]
    [InlineData("temporary")]
    [InlineData("background")]
    [InlineData("agent")]
    [InlineData("changed-guide")]
    [InlineData("unknown-source")]
    [InlineData("changed-facts")]
    [InlineData("missing-request")]
    [InlineData("different-reference")]
    public async Task Setup_ShouldRejectLinkAndKeepPreviewClosed_WhenTheProofIsInvalid(string problem)
    {
        var draft = await Prepare();
        var original = sessions.Current()!;
        peer.Sent(draft.Invocation);
        var thread = peer.Thread;
        switch (problem)
        {
            case "wrong-user":
                peer.User = "different";
                break;
            case "wrong-folder":
                peer.ChatCwd = choice.Home;
                break;
            case "other-thread":
                thread = Guid.NewGuid();
                break;
            case "old-chat":
                peer.Old = true;
                break;
            case "fork":
                peer.Forked = true;
                break;
            case "temporary":
                peer.Ephemeral = true;
                break;
            case "background":
                peer.Source = "exec";
                break;
            case "agent":
                peer.Source = new { subAgent = "review" };
                break;
            case "changed-guide":
                File.AppendAllText(peer.Guide, "changed");
                break;
            case "unknown-source":
                peer.Source = "unknown";
                break;
            case "changed-facts":
                File.AppendAllText(draft.Reference, " ");
                break;
            case "missing-request":
                peer.History = [];
                break;
            case "different-reference":
                peer.History = [new { type = "text", text = draft.Invocation + " extra" }];
                break;
        }
        await Assert.ThrowsAsync<FlowException>(() => setup.Link(thread, draft.Id, default));
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(thread, choice, default));
        Assert.Equal(original, sessions.Current());
        Assert.Empty(peer.Links);
        Assert.Empty(reads.Urls);
        Assert.Empty(projects.List());
        ReadOnlyCalls();
    }

    [Theory]
    [InlineData("turn/start")]
    [InlineData("thread/start")]
    [InlineData("thread/resume")]
    [InlineData("thread/list")]
    [InlineData("item/permissions/requestApproval")]
    public async Task Setup_ShouldRejectMutationsAndBroadHistory_WhenUsingTheNativeAdapter(string method)
    {
        await using ISetupChannel native = new AppServer();
        var denied = await Assert.ThrowsAsync<FlowException>(() => native.Call(method, new { }, default));
        Assert.Equal("Setup can only read Codex status.", denied.Message);
    }

    private sealed record LegacySession(Guid Thread, string Binding, string? Turn, ProjectReview? Review);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Setup_ShouldKeepTheOriginalChat_WhenAnOlderSetupHasNoConfirmedReply(bool active)
    {
        await Prepare();
        var prior = sessions.Current()!;
        var receipt = Guid.NewGuid();
        sessions.Save(new(peer.Thread, prior.Binding, RetryId: receipt, SkillPath: peer.Skill));
        peer.Links.Clear();
        peer.Busy = active;
        await setup.Handle(SetupAction.Retry, default, Guid.NewGuid());
        Assert.Empty(peer.Links);
        var result = await setup.Handle(SetupAction.Retry, default, receipt);
        if (active)
        {
            Assert.Equal(SetupState.Waiting, result.State);
            Assert.Null(sessions.Current()!.Draft);
            Assert.Empty(peer.Links);
            await setup.Handle(SetupAction.Resume, default);
        }
        else
        {
            Assert.Equal(SetupState.Draft, result.State);
            var draft = sessions.Current()!.Draft!;
            peer.Old = true;
            peer.Sent(draft.Invocation, existing: true);
            await Assert.ThrowsAsync<FlowException>(() => setup.Link(Guid.NewGuid(), draft.Id, default));
            await setup.Link(peer.Thread, draft.Id, default);
            await setup.Handle(SetupAction.Retry, default, receipt);
            Assert.Equal(SetupState.Continue, (await setup.Handle(SetupAction.Check, default)).State);
        }
        Assert.Equal($"codex://threads/{peer.Thread:D}", Assert.Single(peer.Links));
        ReadOnlyCalls();
    }

    [Fact]
    public async Task Setup_ShouldResumeTheExistingVerifiedSkillConversation_WhenThePluginHasUpdated()
    {
        await Prepare();
        var old = sessions.Current()!;
        var originalSkill = peer.Entry("1.0.3");
        Assert.NotEqual(originalSkill, peer.Skill);
        sessions.Save(new(peer.Thread, old.Binding, peer.Turn, SkillPath: originalSkill));
        peer.Empty = false;
        peer.History = [new { type = "skill", name = SetupCodex.Skill, path = originalSkill }];
        peer.Links.Clear();
        Assert.Equal(SetupState.Continue, (await setup.Handle(SetupAction.Resume, default)).State);
        Assert.Equal($"codex://threads/{peer.Thread:D}", Assert.Single(peer.Links));
        Assert.Null(sessions.Current()!.Draft);
        ReadOnlyCalls();
    }
}
