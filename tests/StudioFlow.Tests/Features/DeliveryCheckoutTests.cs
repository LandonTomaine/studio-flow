using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Features;
using StudioFlow.Application.Features.CheckDelivery;
using StudioFlow.Application.Features.RecordApproval;
using StudioFlow.Application.Projects;
using StudioFlow.Tests.Delivery;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Features;

public sealed class DeliveryCheckoutTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task CheckDelivery_ShouldBindRealGitAndTestsToOnePr_WhenStartingAHandoff(bool queued, bool firstCheckAfterMerge)
    {
        using var fixture = new PublicationFixture();
        var f = fixture.Host;
        f.CodexDelivery = true;
        var target = f.Project.Map.Targets.Single() with { Delivery = new(Full: "node --test proof.test.mjs") };
        f.Pilot.Map = f.Project.Map with { Targets = [target] };
        f.Project = f.Project with { Map = f.Pilot.Map };
        f.Pilot.Ready();
        var root = Path.Join(f.Folder, "interactive");
        Run? ready = null;
        if (queued)
        {
            f.RunTest = (run, send) => send(new("Delivery report", firstCheckAfterMerge ? "WaitingReview" : "Ready", f.Runs.Get(run.Id).ActiveTurn));
            var request = await f.Add();
            await f.Deliver(request.Id);
            ready = f.Runs.Get(request.Id);
            root = ready.Worktree;
        }
        var folder = Directory.CreateDirectory(Path.Join(root, "checkout")).FullName;
        f.Project = f.Project with { Directories = new() { ["app"] = folder } };
        const string branch = "feature/11_filter";
        fixture.Run = new(Guid.NewGuid(), "pilot", 10, 11, "Filter", "app", Pilot.Remote, "main", target.Workflow,
            target.Validate, Digest.Story(f.Pilot.Story), folder, branch, f.GetUtcNow());
        await fixture.Git("init", "-q", "-b", branch);
        await fixture.Git("remote", "add", "origin", Pilot.Remote);
        var file = Path.Join(folder, "proof.test.mjs");
        await File.WriteAllTextAsync(file, "import test from 'node:test'; test('filter', () => {});");
        await fixture.Git("add", "proof.test.mjs");
        await fixture.Git("commit", "-qm", "Test the filter");
        var head = fixture.Remote = await fixture.Git("rev-parse", "HEAD");
        fixture.Description = "## Demo\n[Search results](https://example.org/demo)";
        f.Pilot.Story = f.Pilot.Story with
        {
            Column = "Validate",
            PullRequests =
            [new("reader", 81, "Filter", "active", $"{Pilot.Remote}/pullrequest/81", head)]
        };
        var test = new CheckDelivery(f.Pilot, f.Pilot, fixture.Repository, f.Runs, f);
        Task<DeliveryReceipt> Check() => test.Handle(f.Project, 10, 11, 81, head, folder,
            [target.Validate, target.Delivery.Full!], default);

        if (ready is not null)
        {
            void Report(Guid dispatch, int number) => File.WriteAllText(Path.Join(root, "delivery-receipt.json"),
                JsonSerializer.Serialize(new
                {
                    run = ready.Id,
                    dispatch,
                    story = 11,
                    repo = Pilot.Remote,
                    @base = "main",
                    branch,
                    commit = head,
                    pr = $"{Pilot.Remote}/pullrequest/{number}",
                    result = firstCheckAfterMerge ? "waiting" : "ready"
                }));
            Report(Guid.NewGuid(), 81);
            await Assert.ThrowsAsync<FlowException>(Check);
            Report(ready.CompletedDispatch!.Value, 82);
            await Assert.ThrowsAsync<FlowException>(Check);
            Report(ready.CompletedDispatch.Value, 81);
        }
        void Merge()
        {
            fixture.PrStatus = "completed";
            var merged = f.Pilot.Story.PullRequests.Single() with { Status = fixture.PrStatus };
            f.Pilot.Story = f.Pilot.Story with { PullRequests = [merged] };
            if (ready is not null)
            {
                f.Runs.Update(ready.Id, r => r with { Stage = Stage.Closed, Pr = merged, Linked = true });
            }
        }

        if (firstCheckAfterMerge)
        {
            Merge();
        }
        var proof = await Check();
        var approval = new RecordApproval(f.Pilot, f.Pilot, f, f.Runs, new(f.Pilot, fixture.Repository, f.Runs, f, f.Pilot));
        Task<Checkpoint> Accept() => approval.Handle(f.Project, 10, new("5.3", "Checked demo", [], [], ["5.2", "5.3"]), default);
        if (!firstCheckAfterMerge)
        {
            await Assert.ThrowsAsync<FlowException>(Accept);
            Merge();
        }

        fixture.PrStatus = "abandoned";
        await Assert.ThrowsAsync<FlowException>(Accept);
        fixture.PrStatus = "completed";
        fixture.Problem = "unconfirmed merge";
        await Assert.ThrowsAsync<FlowException>(Accept);
        fixture.Problem = null;
        var result = await Accept();
        Assert.Equal(proof, Assert.Single(result.Deliveries));
        Assert.Equal((head, branch, 81), (proof.Revision, proof.Review!.Branch, proof.PullRequest));
        await File.AppendAllTextAsync(file, "// uncommitted");
        await Assert.ThrowsAsync<FlowException>(Check);
        Assert.Equal((0, 0, 0, 0), (fixture.Creates, fixture.Pushes, fixture.Updates, f.Writes.Moves));
    }
}
