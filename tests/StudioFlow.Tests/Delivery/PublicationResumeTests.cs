using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Delivery.PublishStory;
using StudioFlow.Application.Projects;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class PublicationResumeTests
{
    private static async Task PrepareTurn(PublicationFixture f, Reviewer choice = Reviewer.AutoReview)
    {
        await f.Prepare(choice);
        f.Run = f.Host.Runs.Update(f.Run.Id, r => r with
        {
            Stage = Stage.Preparing,
            Dispatch = null,
            ActiveTurn = null,
            LastTurn = "implement",
            ModelTurns = 1,
            Publication = new(r.Head!, null)
        });
    }

    private static void UseLocalChecks(RunnerFixture host)
    {
        var target = host.Project.Map.Targets.Single();
        host.Pilot.Map = host.Project.Map with { Targets = [target with { Delivery = new(Full: target.Validate) }] };
        host.Project = host.Project with { Map = host.Pilot.Map };
        host.Pilot.Ready();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Publication_ShouldPreserveReviewerEdits_WhenAnExistingPrNeedsCurrentEvidence(bool current)
    {
        using var f = new PublicationFixture();
        var host = f.Host;
        UseLocalChecks(host);
        await PrepareTurn(f);
        var head = f.Run.Head!;
        var previous = new string('d', 40);
        f.Remote = head;
        var initial = $"Release notes\nEvidence {(current ? head : previous)} https://example.org/demo";
        f.Description = initial;
        host.Runs.Update(f.Run.Id, r => r with
        {
            Pr = new("reader", 81, "Filter", "active", Pilot.Remote + "/pullrequest/81", head),
            Linked = true,
            RemoteHead = head,
            Publication = new(head, head)
        });
        int edits = 0;
        host.PublishCommand = async active =>
        {
            f.Run = active;
            f.AfterSnapshot = () => f.Description = initial + $"\nReviewer edit {++edits}";
            await f.Publish();
            f.AfterSnapshot = null;
        };
        await f.Driver.Handle(f.Run.Id, default);
        Assert.True(edits > 0);
        Assert.Equal((0, 0, 0), (f.Pushes, f.Creates, f.Updates));
        Assert.Equal(initial + $"\nReviewer edit {edits}", f.Description);
        Assert.Equal(Stage.Watching, host.Runs.Get(f.Run.Id).Stage);
        host.Advance();
        await f.Watch.Poll(default);
        var run = host.Runs.Get(f.Run.Id);
        if (!current)
        {
            Assert.Equal("Waiting for evidence", run.Status);
            Assert.Null(run.Checks!.Demo);
            Assert.False(run.ReadyForHandoff);
            Assert.Equal(0, host.Writes.Moves);
            f.Description += $"\nEvidence {head} https://example.org/demo";
            host.Advance();
            await f.Watch.Poll(default);
        }
        var final = host.Runs.Get(f.Run.Id);
        Assert.True(final.VerifiedHandoff, final.PollError ?? final.Message ?? final.Status);
        Assert.Equal(1, host.Writes.Moves);
        Assert.Equal(1, host.Turns);
        Assert.Equal(0, f.Updates);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Publication_ShouldKeepTheBoardReadOnly_WhenTheAccountChangesWithoutAReviewerOverride(bool beforeCommand)
    {
        using var f = new PublicationFixture();
        var host = f.Host;
        UseLocalChecks(host);
        await PrepareTurn(f, Reviewer.User);
        var id = f.Run.Id;
        if (beforeCommand)
        {
            f.Problem = "drift";
        }

        host.PublishCommand = async active =>
        {
            f.Problem = "drift";
            f.Run = active;
            Assert.True((await Assert.ThrowsAsync<FlowException>(() => f.Publish())).Denied);
        };
        await f.Driver.Handle(id, default);
        var stopped = host.Runs.Get(id);
        Assert.Equal(Stage.Blocked, stopped.Stage);
        Assert.Equal(PublishStory.SignIn, stopped.Message);
        Assert.Null(stopped.Review);
        Assert.False(stopped.ReconciliationPending);
        Assert.False(stopped.HoldsSlot);
        Assert.Equal(beforeCommand ? 0 : 1, host.Turns);
        if (!beforeCommand)
        {
            Assert.True(stopped.Publication is { AccessDenied: true, Claimed: true });
        }

        var reads = f.Queries;
        for (int poll = 0; poll < 3; poll++)
        {
            host.Advance();
            await f.Watch.Recover(default);
            await f.Watch.Poll(default);
        }
        Assert.Empty(host.Writes.Comments);
        Assert.Equal(0, host.Writes.Moves);
        Assert.Equal("Build", host.Pilot.Story.Column);
        Assert.Equal((0, 0, 0, reads), (f.Pushes, f.Creates, f.Updates, f.Queries));
        Assert.Null(host.Runs.Get(id).Intent);
        Assert.Null(DispatchPolicy.Next(host.Runs.List()));

        f.Problem = null;
        host.Runs.Beat(new(host.GetUtcNow(), Environment.ProcessId, id));
        host.PublishCommand = async active =>
        {
            Assert.NotEqual(stopped.Publication!.Dispatch, active.Dispatch);
            Assert.Equal(stopped.Publisher, active.Publisher);
            Assert.False(active.Publication!.AccessDenied);
            f.Run = active;
            await f.Publish();
        };
        await host.Controls.Resume(host.Project, id, default);
        await f.Driver.Handle(id, default);
        if (host.Runs.Get(id).Stage == Stage.Preparing)
        {
            await f.Driver.Handle(id, default);
        }

        Assert.Equal(Stage.Watching, host.Runs.Get(id).Stage);
        host.Advance();
        await f.Watch.Poll(default);
        Assert.True(host.Runs.Get(id).VerifiedHandoff);
        Assert.Equal((1, 1, 1), (f.Pushes, f.Creates, host.Writes.Moves));
        Assert.Empty(host.Writes.Comments);
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("tail")]
    [InlineData("multiple")]
    [InlineData("missing-column")]
    public async Task Handoff_ShouldRejectOldPrEvidence_WhenTheAssignedRefCannotBeConfirmed(string issue)
    {
        using var f = new PublicationFixture();
        var host = f.Host;
        UseLocalChecks(host);
        await PrepareTurn(f);
        host.PublishCommand = async active =>
        {
            f.Run = active;
            await f.Publish();
        };
        await f.Driver.Handle(f.Run.Id, default);
        var watched = host.Runs.Get(f.Run.Id);
        Assert.Equal(Stage.Watching, watched.Stage);
        Assert.Equal(f.Remote, watched.Pr!.Revision);
        Assert.Contains($"Evidence {f.Remote} ", f.Description);
        var exact = $"{f.Remote}\t{f.Source}";
        var tail = $"{f.Remote}\trefs/heads/other/{f.Source}";
        f.ListedRefs = issue switch
        {
            "changed" => await f.Git("commit-tree", "HEAD^{tree}", "-p", "HEAD", "-m", "Later push") + "\t" + f.Source,
            "tail" => tail,
            "multiple" => exact + "\n" + tail,
            _ => f.Remote
        };
        host.Advance();
        await f.Watch.Poll(default);
        var held = host.Runs.Get(watched.Id);
        Assert.NotNull(held.PollError);
        Assert.False(held.VerifiedHandoff);
        Assert.Equal("Build", host.Pilot.Story.Column);
        Assert.Equal(0, host.Writes.Moves);
        Assert.Empty(host.Writes.Comments);
        Assert.Equal((1, 1, 0), (f.Pushes, f.Creates, f.Updates));
    }

    private sealed class ProcessExited : Exception;

    private static async Task<Run> DenyCommand(PublicationFixture f, string failure, bool loseConfirmation = false)
    {
        var host = f.Host;
        host.PublishCommand = async active =>
        {
            f.Problem = failure;
            f.Run = active;
            var denied = await Assert.ThrowsAsync<FlowException>(() => f.Publish());
            Assert.True(denied.Denied);
            Assert.False(DispatchPolicy.HasPublicationGrant(host.Runs.Get(active.Id)));
            if (loseConfirmation)
            {
                host.Reply = (_, requested) => requested ?? Reviewer.AutoReview;
            }

            if (failure == "lost-receipt")
            {
                host.ServerCompletedTurn = active.ActiveTurn;
                host.Reply = (_, _) => throw new ProcessExited();
            }
        };
        if (failure == "lost-receipt")
        {
            await Assert.ThrowsAsync<ProcessExited>(() => f.Driver.Handle(f.Run.Id, default));
            var stopped = host.Runs.Get(f.Run.Id);
            Assert.True(stopped.ReviewerLocked && stopped.ReconciliationPending);
            Assert.Equal(Stage.Driving, stopped.Stage);
            host.Reply = null;
            f.Problem = null;
        }
        int queries = f.Queries;
        await f.Driver.Handle(f.Run.Id, default);
        if (failure == "lost-receipt")
        {
            Assert.Equal(queries, f.Queries);
        }

        var saved = host.Runs.Get(f.Run.Id);
        Assert.Equal(Stage.Blocked, saved.Stage);
        Assert.Null(saved.Dispatch);
        Assert.Equal("turn-1", saved.LastTurn);
        Assert.True(saved.Publication is { AccessDenied: true, Claimed: true });
        Assert.Equal(f.Run.Dispatch, saved.Publication.Dispatch);
        Assert.True(saved.ReconciliationPending);
        Assert.True(saved.HoldsSlot);
        Assert.Equal(loseConfirmation, saved.ReviewerLocked);
        if (!loseConfirmation)
        {
            Assert.Equal(PublishStory.SignIn, saved.Message);
        }

        return saved;
    }

    private static async Task<Guid> QueueNext(RunnerFixture next, int story)
    {
        next.Pilot.Story = next.Pilot.Story with { Id = story };
        next.Pilot.Ready();
        return (await next.Add()).Id;
    }

    [Theory]
    [InlineData("permission", 0, 0)]
    [InlineData("pr-denied", 1, 1)]
    [InlineData("lost-receipt", 1, 1)]
    public async Task Resume_ShouldReconcileBeforeReleasingTheSlot_WhenThePublishCommandWasDenied(string failure, int pushes, int requests)
    {
        using var f = new PublicationFixture();
        await PrepareTurn(f);
        var a = f.Host;
        using var b = new RunnerFixture(a.Folder);
        using var c = new RunnerFixture(a.Folder);
        var second = await QueueNext(b, 12);
        var third = await QueueNext(c, 13);
        Guid? Next() => DispatchPolicy.Next(a.Runs.List().Reverse().ToArray())?.Id;
        var saved = await DenyCommand(f, failure);
        Assert.True(saved.Review!.Restored);
        Assert.Equal(Reviewer.User, a.CurrentReviewer);
        Assert.Equal(Reviewer.AutoReview, Assert.Single(a.TurnReviewers));
        Assert.Equal([null, Reviewer.User, null], a.Requests.TakeLast(3));
        Assert.Null(Next());
        f.Problem = null;
        var reads = f.Queries;
        await f.Driver.Handle(saved.Id, default); // A restart alone does not retry the denial.
        Assert.Equal(reads, f.Queries);
        await a.Controls.Resume(a.Project, saved.Id, default);
        Assert.Equal(saved.Id, Next());
        await f.Driver.Handle(saved.Id, default);
        var reconciled = a.Runs.Get(saved.Id);
        Assert.False(reconciled.ReconciliationPending, reconciled.Message);
        Assert.Equal(saved.Publisher, reconciled.Publisher);
        Assert.Equal(saved.Tested, reconciled.Tested);
        Assert.Equal(saved.Thread, reconciled.Thread);
        Assert.Equal(1, a.Turns);
        Assert.Equal((pushes, requests, 0), (f.Pushes, f.Creates, f.Updates));
        await Assert.ThrowsAsync<FlowException>(() => f.Publish()); // Consumed grant.
        if (failure != "lost-receipt")
        {
            Assert.Equal(Stage.Preparing, reconciled.Stage);
            Assert.Equal(saved.Id, Next());
            Assert.Null(reconciled.Publication!.Dispatch);
            Assert.Equal(f.Remote, reconciled.Publication.Previous);
            a.PublishCommand = async active =>
            {
                Assert.NotEqual(saved.Publication!.Dispatch, active.Dispatch);
                Assert.Equal(active.Review!.Dispatch, active.Dispatch);
                Assert.False(active.Publication!.Claimed);
                Assert.False(active.Publication.AccessDenied);
                Assert.True(DispatchPolicy.HasPublicationGrant(active));
                await Assert.ThrowsAsync<FlowException>(() => f.Publish());
                f.Run = active;
                await f.Publish();
            };
            await f.Driver.Handle(saved.Id, default);
        }
        var watching = a.Runs.Get(saved.Id);
        Assert.Equal(Stage.Watching, watching.Stage);
        Assert.True(watching.Review!.Restored);
        Assert.Equal(Reviewer.User, a.CurrentReviewer);
        Assert.Equal(f.Run.Head, watching.Pr?.Revision);
        Assert.Equal(81, watching.Pr?.Number);
        Assert.True(watching.Linked);
        Assert.True(watching.Publication!.Claimed);
        Assert.False(watching.Publication.AccessDenied);
        Assert.All(a.ThreadIds, thread => Assert.Equal(a.Original, thread));
        Assert.Equal(failure == "lost-receipt" ? 1 : 2, a.Turns);
        Assert.Equal((1, failure == "pr-denied" ? 2 : 1, 0), (f.Pushes, f.Creates, f.Updates));
        Assert.Equal(second, Next());
        await b.Deliver(second);
        Assert.Equal(third, Next());
        await c.Deliver(third);
        Assert.Null(Next());
    }

    [Fact]
    public async Task Resume_ShouldRetainTheBarrier_WhenTheReviewerOrRemoteIsAmbiguous()
    {
        using var f = new PublicationFixture();
        await PrepareTurn(f);
        var a = f.Host;
        using var b = new RunnerFixture(a.Folder);
        var second = await QueueNext(b, 12);
        var saved = await DenyCommand(f, "pr-denied", loseConfirmation: true);
        Assert.Null(DispatchPolicy.Next(a.Runs.List()));
        await Assert.ThrowsAsync<FlowException>(() => a.Controls.Resume(a.Project, saved.Id, default));
        a.Reply = null;
        a.Controls.CheckReviewer(saved.Id);
        await f.Driver.Handle(saved.Id, default);
        Assert.True(a.Runs.Get(saved.Id).Review!.Restored);
        Assert.Null(DispatchPolicy.Next(a.Runs.List()));
        foreach (var issue in new[] { "foreign-turn", "reviewer", "drift", "branch-owner", "permission" })
        {
            a.ForeignTurn = issue == "foreign-turn";
            a.ReviewerMismatch = issue == "reviewer";
            f.Problem = issue;
            await a.Controls.Resume(a.Project, saved.Id, default);
            await f.Driver.Handle(saved.Id, default);
            var blocked = a.Runs.Get(saved.Id);
            Assert.Equal(Stage.Blocked, blocked.Stage);
            Assert.Equal(saved.Publication, blocked.Publication);
            Assert.True(blocked.ReconciliationPending);
            await f.Watch.Poll(default);
            Assert.Empty(a.Writes.Comments);
            Assert.Null(DispatchPolicy.Next(a.Runs.List()));
        }
        f.Problem = null;
        f.Description = "Accepted before the connection was lost";
        f.AfterSnapshot = () => a.Controls.Suspend(saved.Id, Hold.Paused);
        await a.Controls.Resume(a.Project, saved.Id, default);
        await f.Driver.Handle(saved.Id, default);
        f.AfterSnapshot = null;
        var held = a.Runs.Get(saved.Id);
        Assert.True(held.Held && held.ReconciliationPending);
        Assert.Equal(saved.Publication, held.Publication);
        Assert.Null(DispatchPolicy.Next(a.Runs.List()));
        await a.Controls.Resume(a.Project, saved.Id, default);
        await f.Driver.Handle(saved.Id, default);
        Assert.Equal(Stage.Watching, a.Runs.Get(saved.Id).Stage);
        Assert.Equal(second, DispatchPolicy.Next(a.Runs.List())?.Id);
        Assert.Equal((1, 1, 0, 1), (f.Pushes, f.Creates, f.Updates, a.Turns));
    }
}
