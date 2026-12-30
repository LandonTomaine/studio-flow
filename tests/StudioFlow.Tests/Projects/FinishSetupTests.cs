using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.FinishSetup;
using StudioFlow.Infrastructure;
using StudioFlow.Infrastructure.Git;
using StudioFlow.Infrastructure.Storage;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Projects;

public sealed partial class FinishSetupTests : IDisposable
{
    private readonly RunnerFixture fixture = new();
    private readonly Policies policies = new();
    private string Repo => Path.Join(fixture.Folder, "catalogue");
    private string Data => Path.Join(fixture.Folder, "profile");
    private string Map => Path.Join(Repo, "studioflow/projects/pilot.json");
    private string Instructions => Path.Join(Repo, "studioflow/workflow.md");
    private string Hook => Path.Join(Repo, ".git/hooks/pre-push");
    private const string Fast = "node --test";
    private const string Test = "import test from 'node:test'; import assert from 'node:assert/strict'; test('availability',()=>assert.equal([1,0].filter(Boolean).length,1));";
    private Studio Open() => new(Data, new Pilot(), buildPolicies: policies);

    public void Dispose() => fixture.Dispose();

    private sealed class Policies : IBuildPolicies
    {
        public bool Offline;
        public int[] Ids = [];
        public Task<int[]> Required(Scope scope, Target target, CancellationToken ct)
        {
            Assert.Equal(Pilot.Scope, scope);
            Assert.Equal(Pilot.Remote, target.Remote);
            if (Offline)
            {
                throw new FlowException("Cannot verify the PR checks.");
            }

            return Task.FromResult(Ids);
        }
    }

    private async Task<string> Git(params string[] args) =>
        (await Checkout.Run(Repo, default, ["-c", "user.name=Fixture", "-c", "user.email=test@example.invalid",
            "-c", "commit.gpgSign=false", .. args])).Require($"Failure in fixture Git {args[0]}.");

    private async Task<SetupStatus> Register(Studio app, bool existing = false, bool deliveryDrafts = false)
    {
        Directory.CreateDirectory(Repo);
        await Git("init", "-q", "-b", "main");
        await Git("remote", "add", "origin", Pilot.Remote);
        await File.WriteAllTextAsync(Path.Join(Repo, "stock.test.mjs"), Test);
        await File.WriteAllTextAsync(Path.Join(Repo, "AGENTS.md"), "Read only the selected work.");
        await Git("add", "stock.test.mjs", "AGENTS.md");
        await Git("commit", "-m", "Starter");
        var target = Pilot.Work.Map.Targets[0] with { Validate = "", Delivery = null };
        var first = new Workspace(Pilot.Work.Map with { Targets = [target] }, Repo, new() { ["app"] = Repo });
        if (existing)
        {
            app.Projects.Save(first); // A pre-upgrade registration has no local progress.
        }
        else
        {
            await app.Register.Handle(first, default);
        }

        if (deliveryDrafts)
        {
            var draftMap = Path.Join(Repo, "studioflow/projects/old-key.json");
            Directory.CreateDirectory(Path.GetDirectoryName(draftMap)!);
            LocalFiles.Write(draftMap, first.Map with { Key = "old-key" });
            await File.WriteAllTextAsync(Instructions, "Unreviewed draft");
        }
        var initial = app.Setup.Status("pilot");
        Assert.Null(initial.Problem);
        Assert.Equal("2", initial.Step);
        Assert.Equal("1", Assert.Single(initial.Checklist(), s => s.Done).Step.Number);
        Assert.All(Assert.Single(initial.Coverage).Rows, row => Assert.Equal("Needs review", row.Decision));
        return initial;
    }

    private async Task<SetupStatus> Start(Studio app, bool existing = false, bool deliveryDrafts = false)
    {
        var initial = await Register(app, existing, deliveryDrafts);
        return await app.Setup.Inspect("pilot", initial.Stamp, "Keep AGENTS.md and link stock.test.mjs.", default);
    }

    [Fact]
    public async Task ContextPlan_ShouldStayOpen_WhenTheChoiceIsEmptyOrStale()
    {
        using var app = Open();
        var before = await Register(app);
        await Assert.ThrowsAsync<FlowException>(() => app.Setup.Inspect("pilot", before.Stamp, " ", default));
        await Assert.ThrowsAsync<FlowException>(() => app.Setup.Inspect("pilot", "stale", "No edits", default));
        Assert.Equal(before.Stamp, app.Setup.Status("pilot").Stamp);
        var confirmed = await app.Setup.Inspect("pilot", before.Stamp, "No edits", default);
        Assert.Equal("3", confirmed.Step);
        Assert.Equal("No edits", confirmed.Project.Setup!.ContextPlan);
        await Assert.ThrowsAsync<FlowException>(() => app.Setup.Inspect("pilot", before.Stamp, "Change it", default));
        Assert.Equal(confirmed.Stamp, app.Setup.Status("pilot").Stamp);
        Assert.Empty(await Git("status", "--porcelain"));
    }

    [Theory]
    [InlineData("hook", "skip")]
    [InlineData("push-hook", "request")]
    public async Task Setup_ShouldRecordTheOptionalHook_WhenTheLastImprovementChoiceAdvancedToFastChecks(string choice, string decision)
    {
        using var app = Open();
        var start = await Start(app);
        var inventory = app.Setup.Decide("pilot", start.Stamp, "app", "review-checks", "acknowledged");
        var next = app.Setup.Decide("pilot", inventory.Stamp, "app", "plan-improvements", "keep");

        var saved = app.Setup.Decide("pilot", next.Stamp, "app", choice, decision);

        Assert.Equal("5.1", saved.Step);
        var repo = Assert.Single(saved.Project.Setup!.Repos!);
        Assert.Null(repo.Fast);
        Assert.Equal(decision == "request" ? HookChoice.Requested : HookChoice.Skipped, choice == "hook" ? repo.Hook : repo.Push);
        Assert.Throws<FlowException>(() => app.Setup.Decide("pilot", next.Stamp, "app", choice, decision));
        Assert.Empty(await Git("status", "--porcelain"));
    }

    [Fact]
    public async Task Setup_ShouldReuseTheTeamsDecisions_WhenJoiningAConfiguredProject()
    {
        using var owner = Open();
        await Plan(owner);
        var map = File.ReadAllText(Map);
        using var member = new Studio(Path.Join(fixture.Folder, "member"), new Pilot(), buildPolicies: policies);
        await member.Register.Join(Repo, "pilot", new(), default);
        var start = member.Setup.Status("pilot");
        var local = await member.Setup.Inspect("pilot", start.Stamp, "Use the team guide.", default);
        Assert.Equal("3", local.Step);
        var review = member.Setup.Decide("pilot", local.Stamp, "app", "review-checks", "acknowledged");

        Assert.Equal("6.2", review.Step);
        Assert.False(review.CanSave);
        var repo = Assert.Single(review.Project.Setup!.Repos!);
        Assert.Equal("keep", repo.QualityPlan);
        Assert.Equal(Fast, repo.Fast);
        Assert.Equal(Fast, repo.Full?.Full);
        Assert.Equal("studioflow/workflow.md", repo.Workflow);
        Assert.False(review.Project.Setup.Verified("app"));
        Assert.Throws<FlowException>(() => member.Setup.Decide("pilot", review.Stamp, "app", "plan-improvements", "changes"));
        Assert.Equal(map, File.ReadAllText(Map));
        Assert.Empty(await Git("status", "--porcelain"));
    }

    private async Task<SetupStatus> Plan(Studio app, bool install = false)
    {
        var start = await Start(app);
        var inventory = app.Setup.Decide("pilot", start.Stamp, "app", "review-checks", "acknowledged");
        var hook = app.Setup.Decide("pilot", inventory.Stamp, "app", install ? "push-hook" : "hook", install ? "request" : "skip");
        var checks = app.Setup.Decide("pilot", hook.Stamp, "app", "plan-improvements", "keep");
        app.Setup.Decide("pilot", checks.Stamp, "app", "fast", Fast);
        var policy = await app.Setup.Policies("pilot", "app", default);
        var full = app.Setup.Decide("pilot", policy.Stamp, "app", "local", Fast);
        var plan = app.Setup.Decide("pilot", full.Stamp, "app", "workflow", "studioflow/workflow.md");
        Assert.Equal("6.2", plan.Step);
        Assert.False(plan.CanSave);
        Assert.Null(plan.Problem);
        Assert.Equal("Current", plan.Checklist().Single(s => s.Step.Number == "6.2").Status);
        Assert.False(File.Exists(Map));
        await Assert.ThrowsAsync<FlowException>(() => app.Setup.Reviewed("pilot", plan.Stamp, default));
        LocalFiles.Write(Map, plan.Plan!);
        await File.WriteAllTextAsync(Instructions, "Test this ticket with node --test. Wait for publication authority.");
        await Git("add", "studioflow");
        await Git("commit", "-m", "Fixture owner approves the delivery files");
        var prepared = app.Setup.Status("pilot");
        Assert.False(prepared.CanSave);
        return await app.Setup.Reviewed("pilot", prepared.Stamp, default);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProjectSetup_ShouldWaitForEachAnswer_WhenReopeningANewOrExistingRegistration(bool existing)
    {
        using var first = Open();
        var observed = await Start(first, existing);
        Assert.Equal("3", observed.Step);
        var repo = Assert.Single(observed.Project.Setup!.Repos!);
        Assert.Equal(Fast, repo.Inspection.Suggested);
        Assert.Contains("AGENTS.md", repo.Inspection.Found);
        Assert.Null(repo.Fast);
        Assert.Equal("Current", observed.Checklist().Single(s => s.Step.Number == "3").Status);
        Assert.Throws<FlowException>(() => first.Setup.Decide("pilot", observed.Stamp, "app", "local", Fast));
        await Assert.ThrowsAsync<FlowException>(() => first.Setup.Save("pilot", observed.Stamp, observed.Project.Directories, default));
        Assert.Throws<FlowException>(() => first.Setup.Decide("pilot", observed.Stamp, "app", "fast", Fast));
        Assert.Throws<FlowException>(() => first.Setup.Decide("pilot", observed.Stamp, "app", "plan-improvements", "keep"));
        var inventory = first.Setup.Decide("pilot", observed.Stamp, "app", "review-checks", "acknowledged");
        Assert.Equal("4", inventory.Step);
        Assert.Throws<FlowException>(() => first.Setup.Decide("pilot", inventory.Stamp, "app", "fast", Fast));
        var choices = first.Setup.Decide("pilot", inventory.Stamp, "app", "plan-improvements", "changes");
        Assert.Equal("5.1", choices.Step);
        Assert.False(File.Exists(Map));
        Assert.False(File.Exists(Hook));
        Assert.Throws<FlowException>(() => first.Setup.Decide("pilot", choices.Stamp, "app", "fast", "node --test && echo ok"));
        var answered = first.Setup.Decide("pilot", choices.Stamp, "app", "fast", Fast);
        Assert.Equal("5.2", answered.Step);
        using var reopened = Open();
        var resume = reopened.Setup.Status("pilot");
        Assert.Equal(answered.Stamp, resume.Stamp);
        Assert.Equal("Keep AGENTS.md and link stock.test.mjs.", resume.Project.Setup!.ContextPlan);
        Assert.Equal(Fast, resume.Project.Setup!.Repos![0].Fast);
        Assert.True(resume.Project.Setup.Repos[0].ExistingChecksReviewed);
        Assert.Equal("changes", resume.Project.Setup.Repos[0].QualityPlan);
        Assert.Null(resume.Project.Setup.Repos[0].Full);
        Assert.Empty(resume.Project.Map.Targets[0].Validate);
        Assert.Throws<FlowException>(() => reopened.Setup.Decide("pilot", observed.Stamp, "app", "fast", Fast));
        Assert.Throws<FlowException>(() => reopened.Setup.Decide("pilot", resume.Stamp, "app", "local", Fast));
        policies.Offline = true;
        await Assert.ThrowsAsync<FlowException>(() => reopened.Setup.Policies("pilot", "app", default));
        var blocked = reopened.Setup.Status("pilot");
        Assert.NotNull(blocked.Problem);
        Assert.Equal("Blocked", blocked.Checklist().Single(s => s.Step.Number == "5.2").Status);
        Assert.Throws<FlowException>(() => reopened.Setup.Decide("pilot", blocked.Stamp, "app", "local", Fast));
        policies.Offline = false;
        policies.Ids = [42];
        var confirmed = await reopened.Setup.Policies("pilot", "app", default);
        Assert.Throws<FlowException>(() => reopened.Setup.Decide("pilot", confirmed.Stamp, "app", "local", Fast));
        Assert.Throws<FlowException>(() => reopened.Setup.Decide("pilot", confirmed.Stamp, "app", "ci", "12"));
        var choice = reopened.Setup.Decide("pilot", confirmed.Stamp, "app", "ci", "42");
        Assert.Equal("6.1", choice.Step);
        Assert.Equal("Not chosen", choice.Checklist().Single(s => s.Step.Optional).Status);
        Assert.Equal("42", choice.Project.Setup!.Repos![0].Full?.Builds);
        Assert.False(File.Exists(Map));
        Assert.False(File.Exists(Hook));
        Assert.Empty(await Git("status", "--porcelain"));
    }

    [Fact]
    public async Task ProjectSetup_ShouldAdvanceToChecks_WhenAnOldMapAndDeliveryDraftAreUntracked()
    {
        using var app = Open();
        var inspected = await Start(app, deliveryDrafts: true);

        Assert.Equal("3", inspected.Step);
        Assert.Equal("pilot", inspected.Project.Key);
        Assert.Null(inspected.Problem);
        Assert.Null(inspected.Plan);
        var repo = Assert.Single(inspected.Project.Setup!.Repos!);
        Assert.Null(repo.Workflow);
        Assert.DoesNotContain("studioflow/workflow.md", repo.Inspection.Found);
        Assert.Equal("Unreviewed draft", await File.ReadAllTextAsync(Instructions));
        Assert.Equal("old-key", LocalFiles.Read<ProjectMap>(Path.Join(Repo, "studioflow/projects/old-key.json")).Key);
        Assert.False(File.Exists(Map));
        Assert.Equal("?? studioflow/", (await Git("status", "--porcelain")).Trim());
    }

    [Fact]
    public async Task Inspection_ShouldLeaveTheCommandOpen_WhenAProjectScriptChecksMoreThanTheUnitTests()
    {
        using var app = Open();
        var home = await CheckoutFor("office", ("README.md", "Looks simple, we're done."), ("home.test.mjs", Test));
        var cards = await CheckoutFor("cards",
            ("ADR.md", "Core must never import the view. Run npm run verify."),
            ("package.json", """{"private":true,"scripts":{"test":"node --test","verify":"node boundary.mjs && node --test"}}"""),
            ("boundary.mjs", """
                import { readFileSync, writeFileSync } from 'node:fs';
                const forbidden = readFileSync('core.mjs', 'utf8').includes('view.mjs');
                writeFileSync('checked', forbidden ? 'blocked' : 'clear');
                if (forbidden) throw Error('Core cannot import the view');
                """),
            ("core.mjs", "export const count = items => items.filter(Boolean).length;"),
            ("view.mjs", "export const label = 'Cards';"),
            ("cards.test.mjs", """
                import test from 'node:test';
                import assert from 'node:assert/strict';
                import { count } from './core.mjs';
                test('counts available cards', () => assert.equal(count([false, true]), 1));
                """));
        var stock = await CheckoutFor("stock", ("stock.test.mjs", Test));
        Target Code(string name) => new(name, Pilot.Scope.Url + "/_git/" + name, "main", "", "");
        var map = Pilot.Work.Map with { HomeRemote = Code("office").Remote, Targets = [Code("cards"), Code("stock")] };
        await app.Register.Handle(new(map, home, new() { ["cards"] = cards, ["stock"] = stock }), default);

        var review = await app.Setup.Inspect("pilot", app.Setup.Status("pilot").Stamp, "Keep ADR.md.", default);

        Assert.Equal("3", review.Step);
        var repos = review.Project.Setup!.Repos!;
        Assert.Equal(["cards", "stock"], repos.Select(r => r.Name));
        Assert.Contains("package.json", repos[0].Inspection.Found);
        Assert.Null(repos[0].Inspection.Suggested);
        Assert.Contains("stock.test.mjs", repos[1].Inspection.Found);
        Assert.Equal(Fast, repos[1].Inspection.Suggested);
        Assert.All(repos, repo => Assert.Null(repo.Fast));
        Assert.False(File.Exists(Path.Join(cards, "checked")));
        var partial = app.Setup.Decide("pilot", review.Stamp, "cards", "review-checks", "acknowledged");
        Assert.Equal("3", partial.Step);
        Assert.Throws<FlowException>(() => app.Setup.Decide("pilot", partial.Stamp, "cards", "plan-improvements", "keep"));

        const string verify = "npm run verify";
        Assert.Equal(1, await RepoChecks.Test(cards, verify, default));
        await File.AppendAllTextAsync(Path.Join(cards, "core.mjs"), "import './view.mjs';");
        Assert.Equal(1, await RepoChecks.Test(cards, Fast, default));
        await Assert.ThrowsAsync<FlowException>(() => RepoChecks.Test(cards, verify, default));
        Assert.Equal("blocked", await File.ReadAllTextAsync(Path.Join(cards, "checked")));
    }

    private async Task<string> CheckoutFor(string name, params (string Path, string Content)[] files)
    {
        var folder = Directory.CreateDirectory(Path.Join(fixture.Folder, name)).FullName;
        (await Checkout.Run(folder, default, "init", "-q", "-b", "main")).Require("Initialize fixture.");
        (await Checkout.Run(folder, default, "remote", "add", "origin", Pilot.Scope.Url + "/_git/" + name)).Require("Set fixture origin.");
        foreach (var file in files)
        {
            await File.WriteAllTextAsync(Path.Join(folder, file.Path), file.Content);
        }
        (await Checkout.Run(folder, default, "add", ".")).Require("Track fixture files.");
        return folder;
    }

    [Theory]
    [InlineData("ui/package.json")]
    [InlineData("tools/validate.mjs")]
    [InlineData("Directory.Build.targets")]
    [InlineData("pytest.ini")]
    public async Task Inspection_ShouldAvoidGuessing_WhenOtherChecksMayRun(string relative)
    {
        using var app = Open();
        var initial = await Register(app);
        var path = Path.Join(Repo, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "");
        await Git("add", relative);

        var status = await app.Setup.Inspect("pilot", initial.Stamp, "Keep AGENTS.md.", default);

        var repo = Assert.Single(status.Project.Setup!.Repos!);
        Assert.Contains(relative, repo.Inspection.Found);
        Assert.Null(repo.Inspection.Suggested);
    }

    [Fact]
    public void Checklist_ShouldKeepPartialAndOptionalChoicesDistinct_WhenTwoReposDiffer()
    {
        var target = Pilot.Work.Map.Targets[0];
        var second = target with { Name = "api", Remote = Pilot.Scope.Url + "/_git/api" };
        var map = Pilot.Work.Map with { Targets = [target, second] };
        var suggested = new Inspection(["stock.test.mjs"], Fast);
        var project = Pilot.Work with
        {
            Map = map,
            Setup = new(Repos: [
                new(target.Name, suggested, Fast, Hook: HookChoice.Skipped),
                new("api", suggested, Hook: HookChoice.Optional)
            ])
        };
        var status = new SetupStatus(project, "5.1", "stamp", null, null, null, null, false);
        var items = status.Checklist().ToDictionary(i => i.Step.Number);
        Assert.True(items["2"].Done);
        Assert.Equal("1 of 2", items["5.1"].Status);
        Assert.False(items["5.1"].Done);
        Assert.Equal("Not done", items["5.2"].Status);
        Assert.Equal("Mixed", items["4.1"].Status);
        Assert.DoesNotContain((status with { Step = "6.3", Import = true }).Checklist(), i => i.Done);
        Assert.DoesNotContain((status with { Step = "1", Locate = true }).Checklist(), i => i.Done);
    }

    [Fact]
    public async Task ProjectSetup_ShouldRejectStaleOrWrongSettings_WhenSavingAnInlineReview()
    {
        using var app = Open();
        var review = await Plan(app);
        Assert.True(review.CanSave);
        Assert.Equal("6.3", review.Step);
        await Assert.ThrowsAsync<FlowException>(() => app.Setup.Save("pilot", review.Stamp, new() { ["app"] = Data }, default));
        var text = await File.ReadAllTextAsync(Instructions);
        await File.WriteAllTextAsync(Instructions, "Unreviewed instructions");
        Assert.False(app.Setup.Status("pilot").CanSave);
        await Assert.ThrowsAsync<FlowException>(() => app.Setup.Save("pilot", review.Stamp, review.Project.Directories, default));
        await File.WriteAllTextAsync(Instructions, text);
        File.Delete(Map);
        var missing = app.Setup.Status("pilot");
        Assert.NotNull(missing.Problem);
        Assert.False(missing.CanSave);
        Assert.Equal("Blocked", missing.Checklist().Single(s => s.Step.Number == "6.2").Status);
        LocalFiles.Write(Map, review.Plan! with { Name = "Unreviewed" });
        await Assert.ThrowsAsync<FlowException>(() => app.Setup.Save("pilot", review.Stamp, review.Project.Directories, default));
        Assert.Empty(app.Projects.Get("pilot").Map.Targets[0].Validate);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProjectSetup_ShouldRequireActualTestsButNotAHook_WhenVerifyingTheReviewedCheckout(bool install)
    {
        using var app = Open();
        var review = await Plan(app, install);
        Assert.False(File.Exists(Hook));
        await Assert.ThrowsAsync<FlowException>(() => app.Setup.Verify("pilot", "app", review.Stamp, [Fast], default));
        await app.Setup.Save("pilot", review.Stamp, review.Project.Directories, default);
        var saved = app.Setup.Status("pilot");
        Assert.Equal("6.4", saved.Step);
        Assert.False((await app.Readiness.Handle(saved.Project, "app", default)).Ready);
        await Assert.ThrowsAsync<FlowException>(() => app.Setup.Verify("pilot", "app", saved.Stamp, ["npm test"], default));
        if (install)
        {
            saved = await app.Setup.InstallPush("pilot", "app", saved.Stamp, Fast, "npm run format:fix", default);
            Assert.Equal(HookChoice.Verified, saved.Project.Setup!.Repos![0].Push);
            var hook = Assert.Single(saved.Checklist(), s => s.Step.Optional);
            Assert.True(hook.Done);
            Assert.Equal("Git · Verified", hook.Status);
            Assert.Contains("node --test </dev/null", await File.ReadAllTextAsync(Hook));
            Assert.Contains("Suggested fix: npm run format:fix", await File.ReadAllTextAsync(Hook));
            Assert.False(File.Exists(Path.Join(Repo, ".git/hooks/pre-commit")));
        }
        else
        {
            Assert.Equal(HookChoice.Skipped, saved.Project.Setup!.Repos![0].Hook);
            await Assert.ThrowsAsync<FlowException>(() => app.Setup.InstallPush("pilot", "app", saved.Stamp, Fast, "npm run format:fix", default));
            Assert.False(File.Exists(Hook));
        }
        var result = await app.Setup.Verify("pilot", "app", saved.Stamp, [Fast], default);
        Assert.True(result.Complete);
        Assert.True((await app.Readiness.Handle(result.Project, "app", default)).Ready);
        var receipt = result.Project.Setup!.Repos![0].Proof!;
        Assert.Equal((1, 1), (receipt.Fast, receipt.Full));
        Assert.Equal(await Git("rev-parse", "HEAD"), receipt.Revision);
        using var again = Open();
        var completed = again.Setup.Status("pilot");
        Assert.True(completed.Complete);
        Assert.All(completed.Checklist().Where(s => !s.Step.Optional), item => Assert.True(item.Done));
        Assert.Equal(install ? "Git · Verified" : "Skipped", completed.Checklist().Single(s => s.Step.Optional).Status);
        await Assert.ThrowsAsync<FlowException>(() => again.Setup.Verify("pilot", "app", saved.Stamp, [Fast], default));
        Assert.Empty(await Git("status", "--porcelain"));
    }

    [Fact]
    public async Task ProjectSetup_ShouldKeepVerification_WhenSavedWorkflowTextChanges()
    {
        using var app = Open();
        var review = await Plan(app);
        await app.Setup.Save("pilot", review.Stamp, review.Project.Directories, default);
        var saved = app.Setup.Status("pilot");
        await File.AppendAllTextAsync(Instructions, " Show the reviewer a short demo.");
        var green = await app.Setup.Verify("pilot", "app", saved.Stamp, [Fast], default);
        Assert.True(green.Complete);
        await File.AppendAllTextAsync(Instructions, " Link that demo in the pull request.");
        var changed = app.Setup.Status("pilot");
        Assert.True(changed.Complete);
        Assert.All(changed.Checklist().Where(s => s.Step.Number is "6.2" or "6.3" or "6.4"), item => Assert.True(item.Done));
        Assert.Equal(green.Project.Setup?.Repos?[0].Proof, changed.Project.Setup?.Repos?[0].Proof);
        Assert.True((await app.Readiness.Handle(changed.Project, "app", default)).Ready);

        await File.WriteAllTextAsync(Instructions, " ");
        Assert.False((await app.Readiness.Handle(changed.Project, "app", default)).Ready);

        await File.WriteAllTextAsync(Instructions, "Current team instructions.");
        Assert.True((await app.Readiness.Handle(changed.Project, "app", default)).Ready);

        var map = changed.Project.Map;
        LocalFiles.Write(Map, map with { Targets = [map.Targets[0] with { Validate = "npm test" }] });
        var blocked = await app.Readiness.Handle(changed.Project, "app", default);
        Assert.False(blocked.Ready);
        Assert.Equal("6.3", blocked.SetupStep);
    }

    [Fact]
    public async Task ProjectSetup_ShouldRequireNewReview_WhenUnsavedInstructionsChange()
    {
        using var app = Open();
        var reviewed = await Plan(app);
        await File.AppendAllTextAsync(Instructions, " Show the reviewer a short demo.");
        Assert.Equal("6.2", app.Setup.Status("pilot").Step);
        await Assert.ThrowsAsync<FlowException>(() =>
            app.Setup.Save("pilot", reviewed.Stamp, reviewed.Project.Directories, default));
    }

    [Fact]
    public async Task ProjectSetup_ShouldRemainBlocked_WhenNoTestsRunOrPoliciesChange()
    {
        using var app = Open();
        var review = await Plan(app);
        await app.Setup.Save("pilot", review.Stamp, review.Project.Directories, default);
        var saved = app.Setup.Status("pilot");
        policies.Ids = [42];
        await Assert.ThrowsAsync<FlowException>(() => app.Setup.Verify("pilot", "app", saved.Stamp, [Fast], default));
        policies.Ids = [];
        File.Move(Path.Join(Repo, "stock.test.mjs"), Path.Join(Repo, "stock.mjs"));
        var retry = app.Setup.Status("pilot");
        await Assert.ThrowsAsync<FlowException>(() => app.Setup.Verify("pilot", "app", retry.Stamp, [Fast], default));
        var failed = app.Setup.Status("pilot");
        Assert.Equal("6.4", failed.Step);
        Assert.False(failed.Complete);
        Assert.NotNull(failed.Problem);
        Assert.False((await app.Readiness.Handle(failed.Project, "app", default)).Ready);
    }
}
