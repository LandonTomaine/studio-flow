using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class CodexDeliveryTests
{
    private static RunnerFixture Reporting(DeliveryReport report)
    {
        var fixture = new RunnerFixture { CodexDelivery = true, SkipTest = true };
        fixture.RunTest = (run, send) => send(new("Delivery report", report.ToString(), fixture.Runs.Get(run.Id).ActiveTurn));
        return fixture;
    }

    [Fact]
    public async Task Turn_ShouldUseTheRegisteredTenant_WhenTheCliDefaultDiffers()
    {
        using var f = Reporting(DeliveryReport.WaitingReview);
        var ticket = await f.Add();
        await f.Driver.Handle(ticket.Id, default);

        var run = f.Runs.Get(ticket.Id);
        var turn = CodexModels.Turn(run, f.LastAssignment);
        var prompt = JsonSerializer.SerializeToElement(turn["input"])[0].GetProperty("text").GetString()!;
        var command = Assert.Single(prompt.Split('\n'), line => line.Contains("az account get-access-token"));
        Assert.Matches(@"^\$session = az account get-access-token --tenant [0-9a-f-]{36} --resource [0-9a-f-]{36} --only-show-errors --output json \| ConvertFrom-Json$", command);
        var other = Guid.NewGuid();
        var script = $$"""
            function az {
                $tenant = '{{other}}'
                if ($args -contains '--tenant') { $tenant = $args[$args.IndexOf('--tenant') + 1] }
                @{ tenant = $tenant; accessToken = 'fixture' } | ConvertTo-Json
            }
            {{command}}
            $session.tenant
            """;
        var response = await StudioFlow.Infrastructure.Processes.Command.Run("pwsh", ["-NoProfile", "-NonInteractive", "-Command", script], f.Folder, default);
        Assert.Equal((0, f.Project.Map.Scope.Tenant.ToString()), (response.Code, response.Output.Trim()));
        Assert.DoesNotContain("az account set", prompt);
        Assert.Contains("continue approved local work", prompt);
        Assert.Contains("only if the scoped session is unavailable", prompt);
        Assert.Equal(["input", "summary", "threadId"], turn.Keys.Order());
    }

    [Fact]
    public async Task Runner_ShouldLetCodexOwnDelivery_WhenANewTicketIsQueued()
    {
        using var fixture = Reporting(DeliveryReport.WaitingReview);
        fixture.BeforeInspect = _ => throw new InvalidOperationException("Only legacy runs inspect Git from the driver.");
        var queued = await fixture.Add();

        await fixture.Driver.Handle(queued.Id, default);
        fixture.Advance();
        await fixture.Watch.Poll(default);

        var waiting = fixture.Runs.Get(queued.Id);
        Assert.Equal((true, "", 1), (waiting.CodexDelivery, waiting.Branch, fixture.Prepared));
        Assert.Equal((0, 0, false), (fixture.Created, fixture.Reviews, DispatchPolicy.HasPublicationGrant(waiting)));
    }

    [Fact]
    public async Task Runner_ShouldReuseTheConversation_WhenCheckingFeedbackAfterReview()
    {
        using var fixture = Reporting(DeliveryReport.WaitingReview);
        var queued = await fixture.Add();
        await fixture.Driver.Handle(queued.Id, default);
        fixture.RunTest = (run, send) => send(new("Delivery report", "Ready", fixture.Runs.Get(run.Id).ActiveTurn));

        await fixture.Controls.Resume(fixture.Project, queued.Id, default);
        await fixture.Driver.Handle(queued.Id, default);

        var finished = fixture.Runs.Get(queued.Id);
        Assert.Equal((fixture.Original, 2, Stage.Closed), (finished.Thread, fixture.Turns, finished.Stage));
        Assert.Equal(("Codex reported ready", false), (finished.Status, finished.VerifiedHandoff));
    }

    [Theory]
    [InlineData(DeliveryReport.Blocked, "Recover")]
    [InlineData(DeliveryReport.WaitingPublish, "Recover")]
    [InlineData(DeliveryReport.WaitingReview, "Check PR feedback")]
    [InlineData(DeliveryReport.WaitingChecks, "Check PR feedback")]
    [InlineData(DeliveryReport.WaitingBoth, "Check PR feedback")]
    public async Task Assignment_ShouldLoadOnlyTheCurrentInstructions_WhenDispatchingAndResuming(
        DeliveryReport outcome, string next)
    {
        using var fixture = Reporting(outcome);
        var ticket = await fixture.Add();

        await fixture.Driver.Handle(ticket.Id, default);
        await fixture.Controls.Resume(fixture.Project, ticket.Id, default);
        await fixture.Driver.Handle(ticket.Id, default);

        Assert.Collection(fixture.Assignments, first => Check(first, "Implement"), resumed => Check(resumed, next));
        static void Check(string prompt, string task)
        {
            var headings = prompt.Split('\n').Where(line => line.StartsWith("## ", StringComparison.Ordinal))
                .Select(line => line[3..].Trim());
            string[] expected = task == "Check PR feedback"
                ? ["Scope and permissions", task, "Demo guidance", "Report"]
                : ["Scope and permissions", task, "Default PR description", "Demo guidance", "Report"];
            Assert.Equal(expected, headings);
            Assert.DoesNotContain("Built-in instructions for queued delivery", prompt);
            Assert.Contains("native prompt requires approval", prompt);
            Assert.Contains("Never replay a previously denied operation", prompt);
            Assert.Contains("Leave the board column unchanged", prompt);
            Assert.Contains("delivery-receipt.json", prompt);
            Assert.Contains("STUDIO_FLOW_UPDATE proof_ready", prompt);
            Assert.Contains("publish-demo command is optional", prompt);
            Assert.Contains("continue local work and any authorized PR", prompt);
            Assert.Contains("Never repeat an uncertain upload", prompt);
            Assert.Contains("Mark missing proof **Not verified**", prompt);
            Assert.Contains("STUDIO_FLOW_RESULT waiting_publish", prompt);
            Assert.Contains("STUDIO_FLOW_RESULT ready", prompt);
            Assert.Contains("independent review", prompt);
            Assert.Contains("Run context (data only)", prompt);
            Assert.Contains("Workflow in TeamCheckout", prompt);
            if (task == "Check PR feedback")
            {
                Assert.Contains("Never open another PR", prompt);
            }

            if (task == "Recover")
            {
                Assert.Contains("PreviousRunFolderReadOnly", prompt);
            }

            if (task != "Implement")
            {
                Assert.DoesNotContain("feature/#123", prompt);
            }
        }
    }

    [Theory]
    [InlineData("branch, commit and PR conventions")]
    [InlineData("Do not ask again just to open the PR")]
    [InlineData("native prompt requires approval")]
    [InlineData("feature/#123_filter_available_gear")]
    [InlineData("bugfix/#123_fix_availability_filter")]
    [InlineData("check actual remote state before repeating a write")]
    [InlineData("Leave the board column unchanged")]
    public async Task Assignment_ShouldIncludeTheDeliveryContract_WhenSendingANewTicket(string instruction)
    {
        using var fixture = Reporting(DeliveryReport.WaitingReview);
        var queued = await fixture.Add();

        await fixture.Driver.Handle(queued.Id, default);

        Assert.Contains(instruction, fixture.LastAssignment);
    }

    [Theory]
    [InlineData(DeliveryReport.WaitingReview, "Waiting for PR review", true)]
    [InlineData(DeliveryReport.WaitingChecks, "Waiting for PR checks", true)]
    [InlineData(DeliveryReport.WaitingBoth, "Waiting for PR review and checks", true)]
    [InlineData(DeliveryReport.WaitingPublish, "Waiting to open PR", false)]
    public async Task Runner_ShouldOfferFeedbackOnlyForAnOpenPr_WhenCodexReportsAWait(
        DeliveryReport report, string status, bool canCheck)
    {
        using var fixture = Reporting(report);
        var queued = await fixture.Add();

        await fixture.Driver.Handle(queued.Id, default);

        var waiting = fixture.Runs.Get(queued.Id);
        Assert.Equal((status, true, canCheck, false),
            (waiting.Status, waiting.WaitingForDelivery, waiting.CanCheckPrFeedback, waiting.ReadyForHandoff));
    }

    [Theory]
    [InlineData(Blocker.Access, null, false)]
    [InlineData(Blocker.Environment, null, false)]
    [InlineData(null, "Unable to reach Codex.", false)]
    [InlineData(null, null, true)]
    public async Task Run_ShouldShowTheBlocker_WhenAnOlderReportStillSaysWaiting(Blocker? blocker, string? message, bool stopped)
    {
        using var fixture = new RunnerFixture { CodexDelivery = true };
        var queued = await fixture.Add();
        var run = queued with
        {
            Stage = Stage.Blocked,
            CodexReport = DeliveryReport.WaitingReview,
            Blocker = blocker,
            Message = message,
            PermissionStopped = stopped
        };

        var state = (run.Status, run.WaitingForDelivery, run.CanCheckPrFeedback);

        Assert.Equal(("Blocked", false, false), state);
    }

    [Fact]
    public async Task Queue_ShouldAcceptStandaloneStory_WhenScopeAndRevisionMatch()
    {
        using var f = new RunnerFixture { CodexDelivery = true, SkipTest = true };
        f.RunTest = async (current, report) => await report(new("Delivery report", "Ready", f.Runs.Get(current.Id).ActiveTurn));
        f.Pilot.Story = f.Pilot.Story with { Parent = null };
        var story = f.Pilot.Story;
        Assert.NotNull((await f.Interactive.Handle(f.Project, null, story.Id, story.Rev, "app", default)).Draft);
        var run = await f.Queue.Handle(f.Project, null, story.Id, "app", default, expectedRevision: story.Rev);
        Assert.Null(run.Feature);
        Assert.Equal(story.Id, f.Runs.Get(run.Id).Story);
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(DeliveryReport.Ready, f.Runs.Get(run.Id).CodexReport);
        Assert.Contains("\"Feature\":null", f.LastAssignment);
        Assert.Null(story.Tags);
        var data = JsonSerializer.Deserialize<JsonElement>(f.LastAssignment.Split('\n').Last());
        var match = data.GetProperty("VerifiedMatch");
        Assert.Equal((f.Project.Key, "app", Pilot.Remote, "Build"),
            (match.GetProperty("Project").GetString(), match.GetProperty("Target").GetString(),
             match.GetProperty("Remote").GetString(), match.GetProperty("Column").GetString()));
        Assert.Contains("If an optional studio: tag is missing, proceed without adding one", f.LastAssignment);
        Assert.Contains("ask for clarification before writing", f.LastAssignment);
        Assert.Equal("Build", f.Pilot.Story.Column);
    }

    [Theory]
    [InlineData("Team Backlog", null, "Match titles", 1, "Start in Build")]
    [InlineData("Build", 10, "Match titles", 1, "standalone User Story")]
    [InlineData("Build", null, null, 1, "acceptance criteria")]
    [InlineData("Build", null, "Match titles", 2, "story changed")]
    public async Task Queue_ShouldRejectStandaloneStory_WhenItFailsAnEligibilityCheck(string column, int? parent,
        string? criteria, int revision, string expected)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        f.Pilot.Story = f.Pilot.Story with { Column = column, Parent = parent, Criteria = criteria };
        var error = await Assert.ThrowsAsync<StudioFlow.Application.Projects.FlowException>(() =>
            f.Queue.Handle(f.Project, null, f.Pilot.Story.Id, "app", default, expectedRevision: revision));
        Assert.Contains(expected, error.Message);
        Assert.Empty(f.Runs.List());
    }

    [Fact]
    public async Task Activity_ShouldGroupCommandChunksSeparately_WhenCommandsInterleave()
    {
        using var f = new RunnerFixture { CodexDelivery = true, SkipTest = true };
        f.RunTest = async (run, report) =>
        {
            await report(new("Summary", "Pick the catalogue tests."));
            await report(new("Command", "node --test", Item: "first"));
            await report(new("Command", "node --test", Item: "second"));
            await report(new("Output", "test output one", Item: "first"));
            await report(new("Output", "clean", Item: "second"));
            await report(new("Output", "test output two", Item: "first"));
            await report(new("Command status", "completed: exit 0", Item: "first"));
            await report(new("Delivery report", "Ready", f.Runs.Get(run.Id).ActiveTurn));
        };
        var run = await f.Add();
        await f.Driver.Handle(run.Id, default);
        var activity = f.Runs.Get(run.Id).Activity;
        var commands = activity.Where(a => a.CommandKey is not null).ToArray();
        Assert.Equal(2, commands.Length);
        Assert.Equal("test output one\ntest output two", commands[0].CommandOutput);
        Assert.Equal("completed: exit 0", commands[0].CommandStatus);
        Assert.Equal("clean", commands[1].CommandOutput);
        Assert.Contains(activity, a => a.Kind == "Summary" && a.CommandKey is null);
        Assert.DoesNotContain(activity, a => a.Kind is "Output" or "Command status");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Continuation_ShouldQueueOneNewChat_WhenManualWorkIsFinished(bool writerConflict)
    {
        using var f = new RunnerFixture { CodexDelivery = true, SkipTest = true };
        var queued = await f.Add(new("alpha", "high", Reviewer.AutoReview));
        var oldThread = Guid.NewGuid();
        var original = f.Runs.Update(queued.Id, run => run with
        {
            Thread = oldThread,
            Stage = Stage.Blocked,
            Hold = writerConflict ? Hold.None : Hold.TakenOver,
            Message = writerConflict ? "The conversation already has an active writer." : "Manual control.",
            LastTurn = "previous-turn",
            ModelTurns = 1
        });

        await Assert.ThrowsAsync<StudioFlow.Application.Projects.FlowException>(
            () => f.Controls.Resume(f.Project, original.Id, default));
        var next = await f.Controls.ContinueInNewChat(f.Project, original.Id, default);
        var repeated = await f.Controls.ContinueInNewChat(f.Project, original.Id, default);
        Assert.Equal(next.Id, repeated.Id);
        Assert.Equal(original.Id, next.ContinuesRun);
        Assert.Equal(original.Story, next.Story);
        Assert.Equal(original.Settings, next.Settings);
        Assert.Null(next.Thread);
        Assert.NotEqual(original.Worktree, next.Worktree);
        Assert.Equal(original.Worktree, next.PreviousRunFolder);
        Assert.Equal(next.Id, DispatchPolicy.Next(f.Runs.List())?.Id);
        Assert.Equal(next.Id, f.Runs.List().Single(r => r.Id == original.Id).ContinuedIn);
        Assert.Equal(oldThread, f.Runs.Get(original.Id).Thread);

        f.RunTest = async (run, report) =>
            await report(new("Delivery report", "WaitingReview", f.Runs.Get(run.Id).ActiveTurn));
        await f.Driver.Handle(next.Id, default);
        Assert.Equal(f.Original, f.Runs.Get(next.Id).Thread);
        Assert.Equal(1, f.Turns);
        Assert.Contains("PreviousRunFolderReadOnly", f.LastAssignment);
        Assert.Contains("## Recover", f.LastAssignment);
        Assert.DoesNotContain("## Implement", f.LastAssignment);
        Assert.Contains("Reuse the existing branch and PR", f.LastAssignment);
        Assert.Contains("Never replay a previously denied operation", f.LastAssignment);
        Assert.Equal(0, f.Created);
        Assert.Equal(0, f.Publications);
    }

    [Fact]
    public async Task Continuation_ShouldRefuseWhileTheOriginalTurnIsActive_WhenStoppingHasNotBeenConfirmed()
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var queued = await f.Add();
        f.Runs.Update(queued.Id, run => run with
        {
            Thread = Guid.NewGuid(),
            Stage = Stage.Blocked,
            Hold = Hold.TakenOver,
            ActiveTurn = "previous-turn"
        });
        await Assert.ThrowsAsync<StudioFlow.Application.Projects.FlowException>(
            () => f.Controls.ContinueInNewChat(f.Project, queued.Id, default));
        Assert.Single(f.Runs.List());
    }

    [Theory]
    [InlineData("valid", true)]
    [InlineData("blocked-after-publication", true)]
    [InlineData("blocked-receipt", true)]
    [InlineData("denied-during-follow-up", true)]
    [InlineData("conflicting-receipt", false)]
    [InlineData("other-host", false)]
    [InlineData("other-repo", false)]
    [InlineData("query", false)]
    [InlineData("story", false)]
    [InlineData("run", false)]
    [InlineData("not-waiting", false)]
    public async Task ReviewLink_ShouldOnlyOpenTheRunRepository_WhenTheReceiptMatches(string variation, bool expected)
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var queued = await f.Add();
        var waiting = queued with
        {
            Stage = Stage.Blocked,
            Blocker = variation == "denied-during-follow-up" ? Blocker.Access : null,
            CodexReport = variation switch
            {
                "blocked-after-publication" or "blocked-receipt" => DeliveryReport.Blocked,
                "denied-during-follow-up" => null,
                _ => DeliveryReport.WaitingReview
            }
        };
        var remote = waiting.Remote.TrimEnd('/');
        var file = System.IO.Path.Combine(waiting.Worktree, "delivery-receipt.json");
        System.IO.Directory.CreateDirectory(waiting.Worktree);
        await System.IO.File.WriteAllTextAsync(file, System.Text.Json.JsonSerializer.Serialize(new
        {
            run = variation == "run" ? Guid.NewGuid() : waiting.Id,
            story = variation == "story" ? waiting.Story + 1 : waiting.Story,
            dispatch = Guid.NewGuid(),
            repo = remote,
            result = variation switch
            {
                "not-waiting" => "ready",
                "blocked-receipt" or "conflicting-receipt" or "denied-during-follow-up" => "blocked",
                _ => "waiting"
            },
            pr = variation switch
            {
                "other-host" => "https://example.org/pullrequest/63",
                "other-repo" => remote + "-other/pullrequest/63",
                "query" => remote + "/pullrequest/63?next=https://example.org",
                _ => remote + "/pullrequest/63"
            }
        }));
        var link = StudioFlow.Infrastructure.Storage.ReportedPullRequest.Read(
            new StudioFlow.Infrastructure.Storage.LocalFiles(f.Folder), f.Project, waiting);
        Assert.Equal(expected ? remote + "/pullrequest/63" : null, link?.Url);
    }

    [Fact]
    public void Updates_ShouldShowPublicMessagesAndMilestones_WhenCodexReportsProgress()
    {
        var thread = Guid.NewGuid();
        var stream = new ActivityStream(thread, "owned", ".", deliveryUpdates: true);
        System.Text.Json.JsonElement Data(string message, string phase, string turn = "owned") =>
            System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                threadId = thread,
                turnId = turn,
                item = new { type = "agentMessage", id = "id", phase, text = message }
            });
        var publicUpdate = Assert.Single(stream.Receive("item/completed", Data("Checking the filters.", "commentary")));
        Assert.Equal("Agent update", publicUpdate.Kind);
        Assert.Equal("Checking the filters.", publicUpdate.Text);
        Assert.Empty(stream.Receive("item/completed", Data("Checking the filters.", "commentary")));
        var withheld = Assert.Single(stream.Receive("item/completed", Data("access token: not-for-display", "commentary")));
        Assert.Equal("[Sensitive activity withheld]", withheld.Text);
        Assert.Empty(stream.Receive("item/completed", Data("STUDIO_FLOW_UPDATE proof_ready", "final_answer")));
        Assert.Empty(stream.Receive("item/completed", Data("STUDIO_FLOW_UPDATE proof_ready", "commentary", "other")));
        var update = Assert.Single(stream.Receive("item/completed", Data("STUDIO_FLOW_UPDATE proof_ready", "commentary")));
        Assert.Equal("Progress", update.Kind);
        Assert.Equal("PR and demo ready.", update.Text);
        Assert.Empty(stream.Receive("item/completed", Data("STUDIO_FLOW_UPDATE proof_ready", "commentary")));
    }

    [Theory]
    [InlineData("Summary\nSTUDIO_FLOW_RESULT ready", DeliveryReport.Ready)]
    [InlineData("Summary\nSTUDIO_FLOW_RESULT waiting\n", DeliveryReport.Waiting)]
    [InlineData("STUDIO_FLOW_RESULT waiting_publish", DeliveryReport.WaitingPublish)]
    [InlineData("STUDIO_FLOW_RESULT waiting_review", DeliveryReport.WaitingReview)]
    [InlineData("STUDIO_FLOW_RESULT waiting_checks", DeliveryReport.WaitingChecks)]
    [InlineData("STUDIO_FLOW_RESULT waiting_both", DeliveryReport.WaitingBoth)]
    [InlineData("STUDIO_FLOW_RESULT ready\nMore prose", null)]
    [InlineData("A command passed.", null)]
    public void DeliveryResult_ShouldRequireTheFinalMarker_WhenParsingCodexStatus(string text, DeliveryReport? expected) =>
        Assert.Equal(expected, AppServer.DeliveryResult(text));
}
