using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Tests.Projects;

public sealed partial class BootstrapTests
{
    private SetupHandoff Handoff() => new(Path.Join(scratch.Folder, "app"), scratch.Folder, 5311);
    private string SetupFile(string name) => Path.Join(scratch.Folder, "setup", name);

    [Fact]
    public async Task Setup_ShouldLeaveProfileWritesToTheSite_WhenTheHelperCanOnlyReadTheDraft()
    {
        var draft = await Prepare();
        peer.Sent(draft.Invocation + "\n");
        var sender = Handoff();
        var host = Handoff();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        Task signal;
        var before = File.ReadAllBytes(SetupFile("active.json"));
        using (File.OpenRead(SetupFile("active.lock")))
        using (File.OpenRead(SetupFile("active.json")))
        {
            signal = sender.Send(peer.Thread, draft.Id, null, cancel.Token);
            Assert.True(File.Exists(sender.Inbox));
            Assert.False(File.Exists(SetupFile("helper-reply.json")));
            Assert.Equal(before, File.ReadAllBytes(SetupFile("active.json")));
            await Assert.ThrowsAsync<IOException>(() => sender.Send(peer.Thread, draft.Id, null, cancel.Token));
        }
        await host.Receive(setup, cancel.Token);
        await signal;
        Assert.False(File.Exists(sender.Inbox));
        var linked = sessions.Current();
        Assert.Equal(peer.Thread, linked?.Thread);
        Assert.Equal(peer.Turn, linked?.Turn);
        Assert.Null(linked?.Review);

        var retry = sender.Send(peer.Thread, draft.Id, null, cancel.Token);
        await Handoff().Receive(OpenSetup(), cancel.Token);
        await retry;
        Assert.Equal(linked, sessions.Current());
        Assert.Equal(SetupState.Continue, (await OpenSetup().Handle(SetupAction.Resume, cancel.Token)).State);
        Assert.Equal($"codex://threads/{peer.Thread:D}", Assert.Single(peer.Links));
        Assert.Empty(reads.Urls);
        Assert.Empty(projects.List());
        ReadOnlyCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Setup_ShouldRetryOnlyTheReceipt_WhenWindowsTemporarilyBlocksItsReplacement(bool review)
    {
        var draft = await Prepare();
        peer.Sent(draft.Invocation);
        if (review)
        {
            await setup.Link(peer.Thread, draft.Id, default);
        }

        var sender = Handoff();
        var host = Handoff();
        var receipt = SetupFile("helper-reply.json");
        LocalFiles.Write(receipt, new Dictionary<string, string> { ["id"] = Guid.NewGuid().ToString("D"), ["problem"] = "stale" });
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var locked = File.OpenRead(receipt);
        if (!OperatingSystem.IsWindows())
        {
            // POSIX permits replacing an open file. Occupy the same destination until retry.
            File.Delete(receipt);
            Directory.CreateDirectory(receipt);
        }
        var signal = sender.Send(peer.Thread, review ? null : draft.Id, review ? choice : null, cancel.Token);
        var error = await Assert.ThrowsAsync<FlowException>(() => host.Receive(setup, cancel.Token));
        Assert.Contains("Cannot save helper-reply.json", error.Message);
        Assert.False(signal.IsCompleted);
        var saved = sessions.Current()!;
        Assert.Equal(peer.Thread, saved.Thread);
        Assert.Equal(review, saved.Review is not null);
        int calls = peer.Calls.Count, lookups = reads.Urls.Count;

        locked.Dispose();
        if (!OperatingSystem.IsWindows())
        {
            Directory.Delete(receipt);
        }

        await host.Receive(setup, cancel.Token);
        await signal;
        Assert.False(File.Exists(sender.Inbox));
        Assert.Equal(calls, peer.Calls.Count);
        Assert.Equal(lookups, reads.Urls.Count);
        Assert.Equal(saved.Review?.Id, sessions.Current()?.Review?.Id);
        if (review)
        {
            // Even a new helper process after a lost confirmation keeps the same verified review.
            var repeat = sender.Send(peer.Thread, null, choice, cancel.Token);
            await Handoff().Receive(OpenSetup(), cancel.Token);
            await repeat;
            Assert.Equal(saved.Review!.Id, sessions.Current()?.Review?.Id);
        }
        Assert.Empty(projects.List());
        ReadOnlyCalls();
    }

    [Fact]
    public async Task Setup_ShouldRejectAnUnrelatedDraftAndAnAlteredPacket_WhenTheyUseTheSameWorkspace()
    {
        var draft = await Prepare();
        var original = sessions.Current();
        peer.Sent(draft.Invocation.Replace(draft.Id.ToString("N"), Guid.NewGuid().ToString("N")));
        var host = Handoff();
        var sender = Handoff();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var signal = sender.Send(peer.Thread, draft.Id, null, cancel.Token);
        byte[] packet;
        using (var input = new FileStream(sender.Inbox, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            packet = new byte[input.Length];
            input.ReadExactly(packet);
        }
        await host.Receive(setup, cancel.Token);
        await Assert.ThrowsAsync<FlowException>(() => signal);
        int calls = peer.Calls.Count;
        Assert.Equal(original, sessions.Current());
        File.Delete(SetupFile("helper-reply.json"));
        // Neither a changed packet nor a prior snapshot is valid.
        packet[0] ^= 1;
        File.WriteAllBytes(sender.Inbox, packet);
        await Handoff().Receive(setup, cancel.Token);
        Assert.False(File.Exists(SetupFile("helper-reply.json")));
        packet[0] ^= 1;
        var replaced = original! with { Binding = "different account" };
        sessions.Save(replaced);
        File.WriteAllBytes(sender.Inbox, packet);
        await Handoff().Receive(setup, cancel.Token);
        Assert.False(File.Exists(SetupFile("helper-reply.json")));
        Assert.Equal(calls, peer.Calls.Count);
        Assert.Equal(replaced, sessions.Current());
        Assert.Empty(projects.List());
        ReadOnlyCalls();
    }
}
