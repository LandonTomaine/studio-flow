using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.ConfigureQueue;
using StudioFlow.Application.Delivery.DriveRun;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Storage;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class CodexOptionsTests
{
    private static readonly QueueSettings Auto = new("beta", "persistent", Reviewer.AutoReview);
    private static JsonElement Json(object data) => JsonSerializer.SerializeToElement(data);

    [Fact]
    public async Task ReviewerChoices_ShouldRequireConfirmedNativeSupport_WhenReviewIsExplicit()
    {
        var policy = Json(new { requirements = new { autoReview = new { requiredOnModels = new[] { "beta" } } } });
        var settings = Json(new { config = new { model_provider = "openai" } });
        var account = Json(new { account = new { type = "chatgpt" } });
        Task<JsonElement> Page(string? cursor) => Task.FromResult(cursor is null
            ? Json(new { data = Array.Empty<object>(), nextCursor = "next" })
            : Json(new { data = new[] { new { name = "guardian_approval", stage = "stable", enabled = true } } }));
        var choices = await ReviewCatalog.Read(policy, settings, account, Page);
        Assert.NotNull(choices);
        Assert.True(choices.Auto);
        Assert.False(choices.Manual("beta"));
        Assert.False(choices.Manual(null));
        Assert.True(choices.Manual("alpha"));
        Assert.Null(await ReviewCatalog.Read(Json(new { }), settings, account, Page));
        Assert.Null(await ReviewCatalog.Read(policy, settings, Json(new { }), Page));
        Assert.Null(await ReviewCatalog.Read(policy, Json(new { config = new { model_provider = "other" } }), account, Page));
        Assert.Null(await ReviewCatalog.Read(policy, settings, account, _ => Page(null)));
        Assert.Null(await ReviewCatalog.Read(policy, settings, account, _ => Task.FromResult(Json(new
        {
            data = new[] {
            new { name = "guardian_approval", stage = "experimental", enabled = true } }
        }))));
        var manual = await ReviewCatalog.Read(Json(new { requirements = (object?)null }), settings, account,
            _ => Task.FromResult(Json(new { data = new[] { new { name = "guardian_approval", stage = "stable", enabled = false } } })));
        Assert.NotNull(manual);
        Assert.False(manual.Auto);
        Assert.True(manual.Manual(null));
    }

    [Fact]
    public async Task ReviewerChoices_ShouldRefuseStaleOrRestrictedOverrides_WhenSavingQueueingOrDispatching()
    {
        using var f = new RunnerFixture();
        var auto = new QueueSettings(Reviewer: Reviewer.AutoReview);
        await f.Defaults.Save(auto, default);
        f.ReviewChoices = new(false, ["beta"]);
        await Assert.ThrowsAsync<FlowException>(() => f.Add());
        await Assert.ThrowsAsync<FlowException>(() => f.Defaults.Save(auto, default));
        await Assert.ThrowsAsync<FlowException>(() => f.Add(Auto with { Reviewer = Reviewer.User }));
        Assert.Equal(auto, (await f.Defaults.Show(default)).Defaults);
        Assert.Empty(f.Runs.List());
        var run = await f.Add(new("alpha", "high", Reviewer.User));
        f.ReviewChoices = null;
        await f.Driver.Handle(run.Id, default);
        Assert.Equal(Stage.Blocked, f.Runs.Get(run.Id).Stage);
        Assert.Equal(0, f.Turns);
        await f.Defaults.Save(new(), default);
        Assert.Equal(new QueueSettings(), (await f.Defaults.Show(default)).Defaults);
    }

    private static ConfigureQueue UserDefaults(RunnerFixture fixture) =>
        new(new QueuePreferences(new LocalFiles(fixture.Folder)), fixture, fixture, userDefaultsOnly: true);

    [Theory]
    [InlineData(true, null, Reviewer.AutoReview)]
    [InlineData(false, null, null)]
    [InlineData(true, Reviewer.User, Reviewer.User)]
    [InlineData(false, Reviewer.AutoReview, Reviewer.AutoReview)]
    public async Task Defaults_ShouldSuggestOnlyAvailableAutoReview_WhenThereIsNoSavedReviewer(
        bool available, Reviewer? saved, Reviewer? expected)
    {
        using var fixture = new RunnerFixture();
        var defaults = UserDefaults(fixture);
        if (saved is not null)
        {
            await defaults.Save(Auto with { Reviewer = saved }, default);
        }

        fixture.ReviewChoices = new(available, []);

        var menu = await defaults.Show(default);

        Assert.Equal((expected, saved), (menu.SelectedReviewer, menu.Defaults.Reviewer));
    }

    [Fact]
    public async Task Defaults_ShouldRequireExplicitChoices_WhenReadingTheLocalFileFails()
    {
        using var fixture = new RunnerFixture();
        var defaults = UserDefaults(fixture);
        File.WriteAllText(Path.Join(fixture.Folder, "queue-defaults.json"), "{");

        var menu = await defaults.Show(default);

        Assert.Equal((false, true, (Reviewer?)null), (menu.HasDefaults, menu.Problem is not null, menu.SelectedReviewer));
    }

    [Fact]
    public async Task Queue_ShouldRejectAStaleSummary_WhenAnotherProjectChangesDefaults()
    {
        using var fixture = new RunnerFixture();
        var first = UserDefaults(fixture);
        await first.Save(Auto, default);
        var displayed = (await first.Show(default)).Defaults;
        var updated = new QueueSettings("alpha", "high", Reviewer.User);
        await UserDefaults(fixture).Save(updated, default);

        await Assert.ThrowsAsync<FlowException>(() => first.Resolve(null, default, displayed));

        Assert.Equal(updated, await first.Resolve(null, default, updated));
    }

    [Theory]
    [InlineData("model")]
    [InlineData("level")]
    [InlineData("reviewer")]
    public async Task Queue_ShouldRecheckTheCatalog_WhenASavedOrOverriddenChoiceDisappears(string missing)
    {
        using var fixture = new RunnerFixture();
        var defaults = UserDefaults(fixture);
        await defaults.Save(Auto, default);
        var displayed = (await defaults.Show(default)).Defaults;
        if (missing == "model")
        {
            fixture.Models = [fixture.Models[0]];
        }

        if (missing == "level")
        {
            fixture.Models[1] = fixture.Models[1] with { Efforts = ["high"] };
        }

        if (missing == "reviewer")
        {
            fixture.ReviewChoices = new(false, []);
        }

        await Assert.ThrowsAsync<FlowException>(() => defaults.Resolve(null, default, displayed));
        await Assert.ThrowsAsync<FlowException>(() => defaults.Resolve(Auto, default));

        var menu = await defaults.Show(default);
        Assert.Equal((false, true, Auto), (menu.HasDefaults, menu.CanChoose, menu.Defaults));
    }

    [Fact]
    public async Task Defaults_ShouldKeepSavedChoices_WhenAnOverrideIsUsedWithAnUnavailableDefault()
    {
        using var fixture = new RunnerFixture();
        var defaults = UserDefaults(fixture);
        await defaults.Save(Auto, default);
        fixture.ReviewChoices = new(false, []);
        var ticket = new QueueSettings("alpha", "medium", Reviewer.User);

        var resolved = await defaults.Resolve(ticket, default);

        Assert.Equal((ticket, Auto), (resolved, (await defaults.Show(default)).Defaults));
    }

    [Fact]
    public async Task Queue_ShouldUseOnlySavedUserChoices_WhenATicketOmitsSettings()
    {
        using var f = new RunnerFixture();
        var defaults = UserDefaults(f);
        await Assert.ThrowsAsync<FlowException>(() => defaults.Resolve(null, default));
        await defaults.Save(Auto, default);
        Assert.Equal(Auto, await defaults.Resolve(new(), default));
        Assert.Equal(Auto, await defaults.Resolve(null, default));
        await Assert.ThrowsAsync<FlowException>(() => defaults.Resolve(new("alpha"), default));
        Assert.Equal(new QueueSettings("alpha", "high", Reviewer.AutoReview),
            await defaults.Resolve(new("alpha", "high"), default));
    }

    [Fact]
    public async Task Queue_ShouldAllowAnotherModel_WhenTheFirstWasRejectedBeforeExecution()
    {
        using var f = new RunnerFixture { CodexDelivery = true };
        var run = await f.Add(Auto);
        const string error = "{\"error\":{\"code\":\"model_not_found\"}}";
        var failed = f.Runs.Update(run.Id, current => current with { Stage = Stage.Blocked, ModelTurns = 1, Message = error });
        Assert.True(failed.CanRetryRejectedModel);
        Assert.False(failed.Note(f.GetUtcNow(), "Command", "attempted work").CanRetryRejectedModel);
        await Assert.ThrowsAsync<FlowException>(() => f.Controls.Resume(f.Project, run.Id, default));
        var ended = f.Controls.ReturnRejectedModelToQueueOptions(run.Id);
        Assert.Equal("Attempt ended", ended.Status);
        var retry = await f.Add(new("alpha", "high", Reviewer.AutoReview));
        Assert.NotEqual(run.Id, retry.Id);
        Assert.Equal("alpha", retry.Settings!.Model);
        Assert.Equal("beta", f.Runs.Get(run.Id).Settings!.Model);
    }

    [Fact]
    public async Task Catalog_ShouldListOnlyVisibleSupportedChoices_WhenLoadingMultiplePages()
    {
        var cursors = new List<string?>();
        var all = await CodexModels.Read(cursor =>
        {
            cursors.Add(cursor);
            return Task.FromResult(cursor is null
                ? Json(new { data = new[] { new { hidden = true } }, nextCursor = "two" })
                : Json(new
                {
                    data = new[] { new { hidden = false, id = "internal", model = "beta", displayName = "Beta",
                        supportedReasoningEfforts = new[] { new { reasoningEffort = "persistent" } } } }
                }));
        });
        Assert.Equal([null, "two"], cursors);
        var visible = Assert.Single(all);
        Assert.Equal("beta", visible.Id);
        Assert.Equal("persistent", Assert.Single(visible.Efforts));
        var choices = new CodexCatalog(all, new(true, []));
        ModelChoice.Verify(Auto, choices);
        Assert.Throws<FlowException>(() => ModelChoice.Verify(Auto with { Effort = "high" }, choices));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"data\":[]}")]
    [InlineData("{\"data\":[],\"nextCursor\":\"loop\"}")]
    [InlineData("{\"data\":[{\"model\":\"alpha\",\"displayName\":\"Alpha\",\"supportedReasoningEfforts\":[]}]}")]
    [InlineData("{\"data\":[{\"model\":\"beta\",\"displayName\":\"Beta\",\"hidden\":false,\"supportedReasoningEfforts\":[{}]}]}")]
    public async Task Catalog_ShouldOfferNoChoice_WhenResultsAreUnverifiable(string body)
    {
        var data = JsonSerializer.Deserialize<JsonElement>(body);
        await Assert.ThrowsAsync<FlowException>(() => CodexModels.Read(_ => Task.FromResult(data)));
    }

    [Fact]
    public async Task Connection_ShouldApplyExactTicketOptions_WhenExecuting()
    {
        using var f = new RunnerFixture();
        var ticket = await f.Add(Auto);
        var initial = CodexModels.Connection(ticket, null, true);
        Assert.Equal(["config", "cwd", "ephemeral", "model"], initial.Keys.Order());
        Assert.Equal("beta", initial["model"]);
        Assert.Equal("{\"model_reasoning_effort\":\"persistent\"}", JsonSerializer.Serialize(initial["config"]));
        var active = ticket with { Thread = f.Original };
        var resume = CodexModels.Connection(active, null, true);
        Assert.Equal(["config", "cwd", "model", "threadId"], resume.Keys.Order());
        Assert.Equal(initial["model"], resume["model"]);
        Assert.Equal(initial["config"], resume["config"]);
        var check = CodexModels.Connection(active, null, false);
        Assert.Equal(["cwd", "threadId"], check.Keys.Order());
        var turn = CodexModels.Turn(active, "work");
        Assert.Equal(["effort", "input", "model", "summary", "threadId"], turn.Keys.Order());
        Assert.Equal("concise", turn["summary"]);
        Assert.Equal("beta", turn["model"]);
        Assert.Equal("persistent", turn["effort"]);
        Assert.Equal(f.Original, turn["threadId"]);
        var inherit = active with { Settings = new() };
        Assert.Equal(["cwd", "threadId"], CodexModels.Connection(inherit, null, true).Keys.Order());
        Assert.Equal(["input", "summary", "threadId"], CodexModels.Turn(inherit, "work").Keys.Order());
        var model = active with { Settings = new("alpha") };
        Assert.DoesNotContain("config", CodexModels.Connection(model, null, true));
        Assert.DoesNotContain("effort", CodexModels.Turn(model, "work"));
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("full")]
    [InlineData("full-policy-change")]
    [InlineData("policy")]
    [InlineData("sandbox")]
    [InlineData("thread")]
    [InlineData("reviewer")]
    [InlineData("model")]
    [InlineData("effort")]
    [InlineData("cwd")]
    public async Task ReviewerNotification_ShouldPreserveNativeControls_WhenChangingReviewer(string change)
    {
        using var f = new RunnerFixture();
        var ticket = (await f.Add(Auto)) with { Thread = f.Original };
        bool full = change is "full" or "full-policy-change";
        var prior = new ThreadInfo(f.Original, null, null, false, false,
            Reviewer: Reviewer.User, Model: "beta", Effort: "persistent", Sandbox: full ? FileSandbox.FullAccess : FileSandbox.ReadOnly);
        var policy = Json("on-request");
        var sandbox = full ? Json(new { type = "dangerFullAccess" }) : Json(new { type = "readOnly", networkAccess = false });
        var data = Json(new
        {
            threadId = change == "thread" ? Guid.NewGuid() : f.Original,
            threadSettings = new
            {
                approvalsReviewer = change == "reviewer" ? "unreported" : "auto_review",
                model = change == "model" ? "alpha" : "beta",
                effort = change == "effort" ? "high" : "persistent",
                cwd = change == "cwd" ? "other" : ticket.Worktree,
                sandboxPolicy = full ? sandbox : Json(new { type = "readOnly", networkAccess = change == "sandbox" }),
                approvalPolicy = change switch { "policy" => "other", "full-policy-change" => "never", _ => "on-request" }
            }
        });
        ThreadInfo Read() => AppServer.VerifySettings(ticket, prior, data, policy, sandbox);
        if (change is "ok" or "full")
        {
            var verified = Read();
            Assert.Equal(Reviewer.AutoReview, verified.Reviewer);
            Assert.Contains(full ? "full access" : "read-only", verified.NativeControls);
        }
        else
        {
            Assert.Throws<FlowException>(Read);
        }
    }

    [Theory]
    [InlineData("deny")]
    [InlineData("takeover")]
    [InlineData("crash")]
    public async Task NativeStop_ShouldLockFurtherTurns_WhenHandoffIsUnconfirmed(string cause)
    {
        using var f = new RunnerFixture { Denied = cause == "deny", Takeover = cause == "takeover" };
        var run = await f.Add(Auto);
        using var stop = new CancellationTokenSource();
        f.OnTurn = current =>
        {
            Assert.True(current.ReviewerLocked);
            Assert.Throws<FlowException>(() => f.Controls.Open(run.Id));
            if (cause == "crash")
            {
                stop.Cancel();
                stop.Token.ThrowIfCancellationRequested();
            }
        };
        if (cause == "crash")
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Driver.Handle(run.Id, stop.Token));
            await f.Driver.Handle(run.Id, default);
            Assert.True(f.Runs.Get(run.Id).UnconfirmedTurn);
            Assert.Throws<FlowException>(() => f.Controls.Open(run.Id));
            f.Controls.ConfirmStopped(run.Id);
        }
        else
        {
            await f.Driver.Handle(run.Id, default);
        }

        await f.Driver.Handle(run.Id, default);
        var saved = f.Runs.Get(run.Id);
        Assert.Equal(1, f.Turns);
        Assert.Equal(0, f.Opened);
        Assert.Equal(Auto, saved.Settings);
        Assert.True(saved.Review?.Restored);
        Assert.False(saved.ReviewerLocked);
        Assert.Equal(cause == "deny", saved.PermissionStopped);
        Assert.Equal(Reviewer.User, f.CurrentReviewer);
        Assert.Null(DispatchPolicy.Next(f.Runs.List()));
        f.Controls.Open(run.Id);
        Assert.Equal(1, f.Opened);
    }
}
