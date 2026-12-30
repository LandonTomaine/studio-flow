using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Tests.Projects;

public sealed partial class BootstrapTests
{
    [Theory]
    [InlineData("", false)]
    [InlineData("\n", false)]
    [InlineData("\r\n", false)]
    [InlineData("\n", true)]
    public async Task Setup_ShouldUseNativeIdentityAndTheInstalledGuide_WhenDesktopFormatsTheFirstMessage(
        string ending, bool withSkill)
    {
        var draft = await Prepare();
        peer.Source = "vscode";
        peer.Sent(draft.Invocation + ending, withSkill);
        peer.Preview = draft.Invocation;
        peer.Command = "\"C:\\\\Program Files\\\\WindowsApps\\\\OpenAI.CodexPrimaryRuntime.fixture\\\\dependencies\\\\native\\\\powershell\\\\pwsh.exe\"" +
            $" -Command \"Get-Content -Raw -Encoding UTF8 -LiteralPath '{peer.Guide.Replace('\\', '/')}'\"";
        peer.GuideOutput = File.ReadAllText(peer.Guide) + "\n";
        peer.Later.Add(Reply("newer"));
        await setup.Link(peer.Thread, draft.Id, default);
        var linked = sessions.Current()!;
        Assert.Equal(peer.Thread, linked.Thread);
        Assert.Equal(peer.Turn, linked.Turn);
        Assert.Null(linked.Later);
        Assert.Null(linked.Review);
        var page = Assert.Single(peer.Calls, request => request.Method == "thread/turns/list");
        Assert.Equal("asc", page.Parameters.GetProperty("sortDirection").GetString());
        Assert.Equal(1, page.Parameters.GetProperty("limit").GetInt32());

        // No re-parsing of desktop command lines, shell output or assistant wording on resume.
        peer.Command = "other";
        peer.GuideOutput = "[truncated]";
        var reopened = OpenSetup();
        await reopened.Link(peer.Thread, draft.Id, default);
        Assert.Equal(linked, sessions.Current());
        Assert.Equal(SetupState.Continue, (await reopened.Handle(SetupAction.Resume, default)).State);
        Assert.Equal($"codex://threads/{peer.Thread:D}", Assert.Single(peer.Links));
        Assert.Empty(projects.List());
        Assert.Empty(reads.Urls);
        ReadOnlyCalls();
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("\r")]
    [InlineData("\n\n")]
    [InlineData("\r\n\r\n")]
    [InlineData("\nnew instructions")]
    [InlineData(" extra\n")]
    public async Task Setup_ShouldRejectExtraContent_WhenTheDesktopPreviewStillMatches(string suffix)
    {
        var draft = await Prepare();
        peer.Sent(draft.Invocation + suffix);
        peer.Preview = draft.Invocation;
        peer.Later.Add(Reply("newer"));
        await Assert.ThrowsAsync<FlowException>(() => setup.Link(peer.Thread, draft.Id, default));
        Assert.Null(sessions.Current()!.PendingThread);
        Assert.Null(sessions.Current()!.Turn);
        Assert.Empty(projects.List());
        ReadOnlyCalls();
    }

    [Fact]
    public async Task Setup_ShouldKeepTheDraftUnclaimed_WhenAnotherChatInTheSameFolderUsesADifferentReference()
    {
        var draft = await Prepare();
        var other = draft.Reference.Replace(draft.Id.ToString("N"), Guid.NewGuid().ToString("N"));
        peer.Sent($"$studio-flow:bootstrap-project \"{other}\"\n");
        var wrong = peer.Thread;
        await Assert.ThrowsAsync<FlowException>(() => setup.Link(wrong, draft.Id, default));
        Assert.Equal(Guid.Empty, sessions.Current()!.Thread);
        Assert.Null(sessions.Current()!.PendingThread);
        peer.Sent(draft.Invocation + "\n");
        await setup.Link(peer.Thread, draft.Id, default);
        await Assert.ThrowsAsync<FlowException>(() => setup.Link(wrong, draft.Id, default));
        Assert.Equal(peer.Thread, sessions.Current()!.Thread);
        Assert.Empty(projects.List());
        ReadOnlyCalls();
    }

    [Fact]
    public async Task Setup_ShouldRecheckTheInstalledFile_WhenAConfirmedGuideChangesBeforeRegistration()
    {
        await Link();
        await setup.Propose(peer.Thread, choice, default);
        var review = sessions.Current()!.Review!;
        var original = File.ReadAllBytes(peer.Guide);
        File.AppendAllText(peer.Guide, "changed");
        Assert.Equal(SetupState.Update, (await setup.Handle(SetupAction.Check, default)).State);
        await Assert.ThrowsAsync<FlowException>(() => setup.Register(review.Id, default));
        Assert.Empty(projects.List());
        File.WriteAllBytes(peer.Guide, original);
        Assert.Equal(review.Id, (await setup.Handle(SetupAction.Check, default)).Review!.Id);
        ReadOnlyCalls();
    }

    private static object Reply(string id, string status = "completed") =>
        new { id, itemsView = "full", status, items = new[] { new { type = "agentMessage", text = "Next question" } } };

    [Theory]
    [InlineData("failed")]
    [InlineData("interrupted")]
    public async Task Setup_ShouldResumeOnlyInTheOriginalChat_WhenTheFirstReplyWasInterrupted(string status)
    {
        var draft = await Prepare();
        peer.Sent(draft.Invocation);
        peer.FirstStatus = status;
        await Assert.ThrowsAsync<FlowException>(() => setup.Link(peer.Thread, draft.Id, default));
        var pending = sessions.Current()!;
        Assert.Equal(peer.Thread, pending.PendingThread);
        Assert.Equal(peer.Turn, pending.PendingTurn);
        Assert.Null(pending.Turn);
        Assert.Null(pending.Review);
        Assert.Equal(SetupState.Pending, (await setup.Handle(SetupAction.Start, default)).State);
        Assert.Empty(peer.Links);
        await Assert.ThrowsAsync<FlowException>(() => setup.Propose(peer.Thread, choice, default));
        await Assert.ThrowsAsync<FlowException>(() => setup.Link(Guid.NewGuid(), draft.Id, default));
        Assert.Empty(reads.Urls);

        peer.Later.Add(Reply("reply"));
        peer.Later.Add(Reply("helper", "inProgress"));
        var resumed = OpenSetup();
        peer.Turn = "replacement";
        await Assert.ThrowsAsync<FlowException>(() => resumed.Link(peer.Thread, draft.Id, default));
        peer.Turn = "first";
        await resumed.Link(peer.Thread, draft.Id, default);
        var linked = sessions.Current()!;
        Assert.Equal(peer.Thread, linked.Thread);
        Assert.Equal(peer.Turn, linked.Turn);
        Assert.Equal("reply", linked.Later?.Turn);
        Assert.Null(linked.PendingThread);
        Assert.Null(linked.PendingTurn);
        Assert.Null(linked.Review);

        // Long conversations keep the exact saved receipt. Rechecks never scan intervening turns.
        for (int i = 0; i < 12; i++)
        {
            peer.Later.Add(Reply($"other-{i}"));
        }

        peer.Calls.Clear();
        await resumed.Link(peer.Thread, draft.Id, default);
        Assert.Equal(linked, sessions.Current());
        var pages = peer.Calls.Where(c => c.Method == "thread/turns/list").Select(c => c.Parameters).ToArray();
        Assert.Equal(2, pages.Length);
        Assert.All(pages, page =>
        {
            Assert.Equal(peer.Thread, page.GetProperty("threadId").GetGuid());
            Assert.Equal(1, page.GetProperty("limit").GetInt32());
            Assert.Equal("asc", page.GetProperty("sortDirection").GetString());
        });
        Assert.Null(pages[0].GetProperty("cursor").GetString());
        Assert.Equal(linked.Later!.Cursor, pages[1].GetProperty("cursor").GetString());
        await Assert.ThrowsAsync<FlowException>(() => resumed.Link(Guid.NewGuid(), draft.Id, default));
        await resumed.Propose(peer.Thread, choice, default);
        var review = sessions.Current()!.Review!;
        Assert.NotNull(review.Selection);
        Assert.Empty(projects.List());

        peer.Later[0] = Reply("different");
        await Assert.ThrowsAsync<FlowException>(() => resumed.Register(review.Id, default));
        peer.Later[0] = Reply("reply", "inProgress");
        await Assert.ThrowsAsync<FlowException>(() => resumed.Register(review.Id, default));
        Assert.Empty(projects.List());
        peer.Later[0] = Reply("reply");
        await resumed.Register(review.Id, default);
        Assert.Single(projects.List());
        await Assert.ThrowsAsync<FlowException>(() => resumed.Link(peer.Thread, draft.Id, default));
        Assert.Empty(peer.Links);
        ReadOnlyCalls();
    }

    // Exact 1.0.3 persisted shape, including an optional pre-registration selection.
    private sealed record PreviousSetup(Guid Thread, string Binding, string Turn, ProjectReview? Review,
        Guid? RetryId, string SkillPath);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Setup_ShouldPreserveTheOriginalBindingAndConsent_WhenLoadingVersion103(bool reviewed)
    {
        var location = Path.Join(scratch.Folder, "setup", "active.json");
        string Binding(string folder) => Digest.Of(folder, scratch.Folder, peer.Home, peer.User, "http://127.0.0.1:5311");
        var previous = new PreviousSetup(peer.Thread, Binding(peer.Folder), peer.Turn, null, null, peer.Entry("1.0.3"));
        peer.Empty = false;
        peer.History = [new { type = "skill", name = SetupCodex.Skill, path = previous.SkillPath }];
        var oldGuide = Path.Join(Path.GetDirectoryName(previous.SkillPath)!, "references", "checklist.md");
        peer.Command = $"Get-Content -Raw -LiteralPath '{oldGuide}'";
        LocalFiles.Write(location, previous);
        if (reviewed)
        {
            await setup.Propose(peer.Thread, choice, default);
            previous = previous with { Review = sessions.Current()!.Review };
            Assert.NotNull(previous.Review?.Selection);
            LocalFiles.Write(location, previous);
        }

        var original = File.ReadAllBytes(location);
        var saved = sessions.Current()!;
        var different = saved with { Binding = Binding(Path.Join(scratch.Folder, "elsewhere")) };
        Assert.Equal(SetupState.WrongSession, await peer.Adapter().Inspect(different, default));
        Assert.Equal(SetupState.WrongSession, await peer.Adapter(port: 5522).Inspect(saved, default));
        Assert.Equal(SetupState.WrongSession, await peer.Adapter(Path.Join(scratch.Folder, "other-data")).Inspect(saved, default));
        peer.User = "another-account";
        Assert.Equal(SetupState.WrongSession, await peer.Adapter().Inspect(saved, default));
        peer.User = "test-account";
        var resumed = OpenSetup();
        var start = await resumed.Handle(SetupAction.Start, default);
        Assert.Equal(SetupState.Continue, start.State);
        Assert.Null(start.Draft);
        Assert.Empty(peer.Links);
        Assert.Equal(previous.Review?.Id, start.Review?.Id);
        Assert.Equal(SetupState.Continue, (await resumed.Handle(SetupAction.Resume, default)).State);
        var state = await resumed.Handle(SetupAction.Check, default);
        Assert.Equal(SetupState.Continue, state.State);
        Assert.Equal(previous.Review?.Id, state.Review?.Id);
        Assert.Equal(previous.Review?.Selection?.Home, state.Review?.Selection?.Home);
        Assert.Equal($"codex://threads/{peer.Thread:D}", Assert.Single(peer.Links));
        Assert.Equal(original, File.ReadAllBytes(location));
        Assert.Empty(projects.List());
        if (!reviewed)
        {
            await resumed.Propose(peer.Thread, choice, default);
        }

        var approval = sessions.Current()!.Review!;
        Assert.NotNull(approval.Selection);
        await Assert.ThrowsAsync<FlowException>(() => resumed.Register(Guid.NewGuid(), default));
        Assert.Empty(projects.List());
        await resumed.Register(approval.Id, default);
        Assert.Single(projects.List());
        Assert.Null(sessions.Current());
        ReadOnlyCalls();
    }
}
