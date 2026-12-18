using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Delivery.PublishStory;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Git;
using StudioFlow.Infrastructure.Processes;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class PublicationIdentityTests
{
    [Fact]
    public void ExactHead_ShouldRequireOneExactRef_WhenReadingGitOutput()
    {
        const string source = "refs/heads/assigned";
        var sha = new string('b', 40);
        var row = $"{sha}\t{source}";
        string? Read(string value) => DeliveryRepository.ExactHead(new(0, value), source);
        Assert.Null(Read(""));
        foreach (var suffix in new[] { "", "\n", "\r\n" })
        {
            Assert.Equal(sha, Read(row + suffix));
        }

        Assert.Throws<FlowException>(() => DeliveryRepository.ExactHead(new(1, ""), source));
        foreach (var reply in new[] { " ", "\n", sha, row + "\n" + row, row + "\tother", row + "\n\n",
            $"{sha}\trefs/heads/Assigned", $"{sha}\trefs/heads/nested/{source}", $"xyz\t{source}", $"{new string('0', 40)}\t{source}" })
        {
            Assert.Throws<FlowException>(() => Read(reply));
        }
    }

    [Fact]
    public async Task PublishStory_ShouldBindBothTransports_WhenTheAmbientAccountAndGitHelperAreWrong()
    {
        using var f = new PublicationFixture();
        await f.Prepare();
        var command = AppServer.PublicationCommand(f.Run, CreateRunner(f));
        Assert.Contains($"--publish {f.Run.Id:D} {f.Run.Dispatch:D}", command);
        Assert.DoesNotContain(Pilot.Remote, command);
        Assert.DoesNotContain(Pilot.Scope.Tenant.ToString(), command);
        Assert.Throws<FlowException>(() => AppServer.PublicationCommand(f.Run with { Purpose = Purpose.Verify }, f.Host.Folder));
        await f.Publish();
        Assert.Equal((1, 1, 0), (f.Pushes, f.Creates, f.Updates));
        Assert.Equal(f.Run.Head, f.Remote);
        Assert.Contains($"Evidence {f.Remote} {Pilot.Remote}?path=%2Fproof.md&version=GC{f.Remote}", f.Description);
        Assert.Equal(2, f.Credentials); // one preflight, one credential for the entire publication
        Assert.Equal(4, f.Permissions);
        Assert.True(f.GitCalls > 2 && f.Queries > 6);
        var saved = f.Host.Runs.Get(f.Run.Id);
        Assert.True(saved.Publication!.Claimed);
        Assert.DoesNotContain("project-fixture", JsonSerializer.Serialize(saved));
        await Assert.ThrowsAsync<FlowException>(() => f.Publish());
        Assert.Equal((1, 1, 0), (f.Pushes, f.Creates, f.Updates));
    }

    private static string CreateRunner(PublicationFixture f)
    {
        File.WriteAllText(Path.Join(f.Host.Folder, OperatingSystem.IsWindows() ? "StudioFlow.Runner.exe" : "StudioFlow.Runner"), "");
        return f.Host.Folder;
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("mismatch")]
    [InlineData("drift")]
    [InlineData("repo")]
    [InlineData("permission")]
    [InlineData("git-denied")]
    [InlineData("pr-denied")]
    public async Task PublishStory_ShouldStopWithoutRetry_WhenIdentityOrPermissionCannotBeConfirmed(string issue)
    {
        using var f = new PublicationFixture();
        await f.Prepare();
        f.Problem = issue;
        var failure = await Assert.ThrowsAsync<FlowException>(() => f.Publish());
        Assert.True(failure.Denied);
        Assert.Equal(PublishStory.SignIn, failure.Message);
        Assert.True(f.Host.Runs.Get(f.Run.Id).Publication!.AccessDenied);
        await Assert.ThrowsAsync<FlowException>(() => f.Publish());
        Assert.Equal(issue is "git-denied" or "pr-denied" ? 1 : 0, f.Pushes);
        Assert.Equal(issue == "pr-denied" ? 1 : 0, f.Creates);
        Assert.Equal(0, f.Updates);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishStory_ShouldReuseOnlyMatchingEffects_WhenTheRemoteAlreadyAcceptedWork(bool linked)
    {
        using var f = new PublicationFixture();
        await f.Prepare();
        f.Remote = f.Run.Head;
        if (linked)
        {
            f.Description = $"Evidence {f.Remote} https://example.org/demo";
        }

        await f.Publish();
        Assert.Equal((0, linked ? 0 : 1, 0), (f.Pushes, f.Creates, f.Updates));
        var read = await f.Repository.Inspect(f.Host.Project, f.Run, default);
        Assert.True(read.Linked);
        Assert.False(DispatchPolicy.CanWatch(f.Run, read));
        Assert.True(DispatchPolicy.CanWatch(f.Host.Runs.Get(f.Run.Id), read));
        Assert.Equal(81, read.Pr?.Number);
        Assert.Equal(f.Run.Head, read.Pr?.Revision);
    }

    [Fact]
    public async Task PublishStory_ShouldLeaveProofPending_WhenOnlyExternalEvidenceWillBeAvailable()
    {
        using var f = new PublicationFixture();
        await f.Prepare();
        await f.Publish(proof: "-");
        Assert.Equal((1, 1, 0), (f.Pushes, f.Creates, f.Updates));
        Assert.DoesNotContain("Evidence ", f.Description);
    }

    [Theory]
    [InlineData("branch-owner")]
    [InlineData("pr-owner")]
    [InlineData("diverged")]
    [InlineData("push-url")]
    [InlineData("push-mapping")]
    public async Task PublishStory_ShouldRefuseWrites_WhenTheTargetOrOwnerIsUnknown(string issue)
    {
        using var f = new PublicationFixture();
        await f.Prepare();
        f.Problem = issue;
        if (issue == "push-url")
        {
            await f.Git("remote", "set-url", "--push", "origin", Pilot.Remote + "-other");
        }
        else if (issue == "push-mapping")
        {
            await f.Git("config", "url.https://example.invalid/.pushInsteadOf", Pilot.Remote);
        }
        else
        {
            f.Remote = issue == "diverged" ? new string('d', 40) : f.Run.Head;
        }

        if (issue == "pr-owner")
        {
            f.Description = "another publisher";
        }

        await Assert.ThrowsAsync<FlowException>(() => f.Publish());
        Assert.Equal((0, 0, 0), (f.Pushes, f.Creates, f.Updates));
    }

    [Fact]
    public async Task PublishStory_ShouldRequireAValidGrantAndHeartbeat_WhenTheDispatchIsReplayed()
    {
        using var f = new PublicationFixture();
        await f.Prepare();
        var calls = f.Credentials;
        var run = f.Run;
        await Assert.ThrowsAsync<FlowException>(() => f.Publish(Guid.NewGuid()));
        await Assert.ThrowsAsync<FlowException>(() => f.Publish(proof: "../outside"));
        await Assert.ThrowsAsync<FlowException>(() => f.CommandHandler.Handle(run.Id, Guid.NewGuid(), f.Host.Original, run.Worktree, "proof.md", default));
        await Assert.ThrowsAsync<FlowException>(() => f.CommandHandler.Handle(run.Id, run.Dispatch!.Value, f.Host.Original, f.Host.Folder, "proof.md", default));
        foreach (var invalid in new[] { run with { Hold = Hold.Paused }, run with { Purpose = Purpose.Verify },
            run with { ActiveTurn = null }, run with { ReviewerMismatch = true }, run with { PermissionStopped = true },
            run with { Tested = run.Tested! with { Tests = 0 } }, run with { Head = new string('c', 40) } })
        {
            f.Host.Runs.Update(run.Id, _ => invalid);
            await Assert.ThrowsAsync<FlowException>(() => f.Publish());
            Assert.False(f.Host.Runs.Get(run.Id).Publication!.Claimed);
        }
        f.Host.Runs.Update(run.Id, _ => run);
        f.Host.Advance();
        await Assert.ThrowsAsync<FlowException>(() => f.Publish());
        f.Host.Runs.Beat(new(f.Host.GetUtcNow(), Environment.ProcessId, run.Id));
        f.Slot.Dispose();
        await Assert.ThrowsAsync<FlowException>(() => f.Publish());
        Assert.Equal(calls, f.Credentials);
        Assert.Equal((0, 0, 0), (f.Pushes, f.Creates, f.Updates));
    }

    [Fact]
    public void AzureCli_ShouldRejectExpiredOrUnscopedCredentials_WhenReadingTheLocalReceipt()
    {
        var now = DateTimeOffset.UtcNow;
        CommandResult Result(Guid tenant, int minutes) => new(0, JsonSerializer.Serialize(new
        {
            tenant,
            accessToken = "fixture",
            expires_on = now.AddMinutes(minutes).ToUnixTimeSeconds()
        }));
        Assert.Equal("fixture", AzureCli.ReadResult(Result(Pilot.Scope.Tenant, 60), Pilot.Scope.Tenant, now).Token);
        var mismatch = Assert.Throws<FlowException>(() => AzureCli.ReadResult(Result(Guid.NewGuid(), 60), Pilot.Scope.Tenant, now));
        Assert.True(mismatch.Denied);
        Assert.Contains("different directory", mismatch.Message);
        Assert.DoesNotContain("fixture", mismatch.Message);
        foreach (var response in new[] { Result(Pilot.Scope.Tenant, -1),
            Result(Pilot.Scope.Tenant, 1), new CommandResult(0, "{}"), new CommandResult(1, "denied") })
        {
            Assert.True(Assert.Throws<FlowException>(() => AzureCli.ReadResult(response, Pilot.Scope.Tenant, now)).Denied);
        }
    }
}
