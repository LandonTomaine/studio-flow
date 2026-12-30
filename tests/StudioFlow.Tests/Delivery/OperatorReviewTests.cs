using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class OperatorReviewTests
{
    private static JsonElement Request(Run run, string command = "node --test", string? cwd = null, string method = "item/commandExecution/requestApproval", string kind = "command", string? environmentId = null, string turn = "turn-1") =>
        JsonSerializer.SerializeToElement(new
        {
            id = 42,
            method,
            @params = new
            {
                threadId = run.Thread,
                turnId = turn,
                itemId = "item-1",
                command,
                cwd = cwd ?? run.Worktree,
                kind,
                environmentId,
                reason = "Untrusted prose must never form part of the command.",
                proposedExecpolicyAmendment = new[] { "node" }
            }
        });

    [Fact]
    public async Task OperatorReview_ShouldDisplayOnlyTheMatchingCommand_WhenARequestArrives()
    {
        using var f = new RunnerFixture();
        var run = (await f.Add()) with { Thread = f.Original };
        var message = Request(run);
        Assert.Equal("node --test", OperatorReview.Inspect(message, run, "turn-1"));
        Assert.Null(OperatorReview.Inspect(message, run, "turn-2"));
        Assert.Null(OperatorReview.Inspect(message, run with { Thread = Guid.NewGuid() }, "turn-1"));
        Assert.Null(OperatorReview.Inspect(message, run with { Hold = Hold.Paused }, "turn-1"));
        Assert.Null(OperatorReview.Inspect(Request(run, cwd: run.Worktree + "-other"), run, "turn-1"));
        Assert.Null(OperatorReview.Inspect(Request(run, method: "item/permissions/requestApproval"), run, "turn-1"));
        Assert.Null(OperatorReview.Inspect(Request(run, kind: "stdin"), run, "turn-1"));
        Assert.Equal("node --test", OperatorReview.Inspect(Request(run, environmentId: "local"), run, "turn-1"));
        Assert.Null(OperatorReview.Inspect(Request(run, environmentId: "other"), run, "turn-1", out var problem));
        Assert.Contains("local environment", problem);
        Assert.Null(OperatorReview.Inspect(Request(run, environmentId: "local-remote"), run, "turn-1"));
        var noOneTime = JsonSerializer.SerializeToElement(new
        {
            id = "req",
            method = "item/commandExecution/requestApproval",
            @params = new
            {
                threadId = run.Thread,
                turnId = "turn-1",
                itemId = "cmd",
                command = "node --test",
                cwd = run.Worktree,
                availableDecisions = new[] { "decline", "cancel" }
            }
        });
        Assert.Null(OperatorReview.Inspect(noOneTime, run, "turn-1", out var reason));
        Assert.Contains("one-time", reason);
        Assert.Null(OperatorReview.Inspect(Request(run, command: new string('x', 1820)), run, "turn-1"));
        Assert.Null(OperatorReview.Inspect(Request(run, command: "authorization: EXAMPLE"), run, "turn-1"));
        Assert.Null(OperatorReview.Inspect(Request(run, command: "a\u202Eb"), run, "turn-1"));
    }

    [Theory]
    [InlineData("git push origin HEAD")]
    [InlineData("pwsh -Command \"git.exe -C . push origin HEAD\"")]
    [InlineData("az.cmd repos pr create --title Example")]
    [InlineData("az repos pr update --id 123")]
    public async Task OperatorReview_ShouldWithholdPublication_WhenTheDispatchHasNoCurrentGrant(string command)
    {
        using var f = new RunnerFixture();
        var queued = await f.Add();
        await f.Driver.Handle(queued.Id, default);
        var candidate = f.Runs.Get(queued.Id);
        Assert.True(candidate.LocalPassed);
        Run? authorized = null;
        f.OnTurn = r => authorized = r;
        await f.Driver.Handle(queued.Id, default);
        var publish = Assert.IsType<Run>(authorized);
        string turn = Assert.IsType<string>(publish.ActiveTurn);
        var request = Request(publish, command, turn: turn);
        Assert.Equal(command, OperatorReview.Inspect(request, publish, turn));
        foreach (var early in new[]
        {
            candidate,
            publish with { Purpose = Purpose.Implement },
            publish with { Purpose = Purpose.Feedback },
            publish with { Purpose = Purpose.Verify },
            publish with { Dispatch = Guid.NewGuid() },
            publish with { Head = new string('c', 40) },
            publish with { Tested = null }
        })
        {
            Assert.Null(OperatorReview.Inspect(request, early, turn, out var issue));
            Assert.Contains("tested revision", issue);
            Assert.Equal("node --test", OperatorReview.Inspect(Request(early, turn: turn), early, turn));
        }
    }

    [Fact]
    public void OperatorReview_ShouldRejectReuse_WhenConfirmingOneCommand()
    {
        const string nonce = "123456789ABC";
        Assert.True(OperatorReview.Matches("allow 123456789ABC", nonce));
        Assert.False(OperatorReview.Matches("allow 123456789ABC", "123456789ABD"));
        Assert.False(OperatorReview.Matches("allow all", nonce));
        Assert.False(OperatorReview.Matches("allow ", ""));
        Assert.False(OperatorReview.Matches("yes", nonce));
        Assert.False(OperatorReview.Matches("", nonce));
        Assert.False(OperatorReview.Matches("allow 123456789ABC ", nonce));
    }

    [Fact]
    public async Task OperatorReview_ShouldStop_WhenRestartingWithAnUnansweredRequest()
    {
        using var f = new RunnerFixture();
        var run = await f.Add();
        var pending = f.Runs.Update(run.Id, r => r with
        {
            Stage = Stage.Driving,
            Thread = f.Original,
            ActiveTurn = "turn-1",
            Dispatch = Guid.NewGuid(),
            AwaitingPermission = true
        });
        Assert.Contains("decision", pending.Status);
        await f.Driver.Handle(run.Id, default);
        var result = f.Runs.Get(run.Id);
        Assert.Equal(Stage.Blocked, result.Stage);
        Assert.False(result.AwaitingPermission);
        Assert.True(result.UnconfirmedTurn);
        Assert.Equal(f.Original, result.Thread);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        Assert.Equal(0, f.Turns);
        Assert.Equal(0, f.Connections);
    }
}
