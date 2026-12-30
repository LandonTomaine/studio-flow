using System.Text.Json;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.RegisterProject;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Git;
using StudioFlow.Infrastructure.Processes;
using StudioFlow.Infrastructure.Storage;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class CheckoutTests
{
    internal static async Task<string> Git(string folder, params string[] args)
    {
        var result = await Checkout.Run(folder, default, ["-c", "user.name=Studio Flow tests",
            "-c", "user.email=test@example.invalid", "-c", "commit.gpgSign=false", .. args]);
        return result.Require($"Git {args[0]} failed in the isolated fixture.");
    }

    private static async Task Init(string folder, string remote, string branch = "main")
    {
        Directory.CreateDirectory(folder);
        await Git(folder, "init", "-q", "-b", branch);
        await Git(folder, "remote", "add", "origin", remote);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisterProject_ShouldBindOnlyMatchingOrigins_WhenJoiningOneOrSeveralRepos(bool multiple)
    {
        using var scratch = new RunnerFixture();
        string home = Path.Combine(scratch.Folder, "home");
        string other = Path.Combine(scratch.Folder, "other");
        const string second = Pilot.Remote + "-api";
        await Init(home, Pilot.Remote);
        var target = Pilot.Work.Map.Targets[0];
        Target api = target with { Name = "api", Remote = second, Workflow = "api-workflow.md", Validate = "dotnet test" };
        var project = Pilot.Work.Map with { Targets = multiple ? [target, api] : [target] };
        LocalFiles.Write(Path.Join(home, "studioflow", "projects", "pilot.json"), project);
        var files = new ProjectFiles(new LocalFiles(scratch.Folder));
        var register = new RegisterProject(files, new Checkout());
        Dictionary<string, string> paths = [];
        if (multiple)
        {
            await Init(other, second);
            await Assert.ThrowsAsync<FlowException>(() => register.Join(home, project.Key, new() { ["api"] = home }, default));
            Assert.Empty(files.List());
            paths["api"] = other;
        }
        var joined = await register.Join(home, project.Key, paths, default);
        Assert.Equal(home, joined.TargetPath("app"));
        Assert.Equal(Pilot.Remote, joined.Map.HomeRemote);
        Assert.Equal(multiple ? 2 : 1, joined.Directories.Count);
        if (!multiple)
        {
            return;
        }

        Assert.Equal(other, joined.TargetPath("api"));
        Assert.Equal(api, files.Get(project.Key).Map.Targets.Single(t => t.Name == "api"));
    }

    [Theory]
    [InlineData("https://example.invalid/reader")]
    [InlineData("https://dev.azure.com/example/other/_git/reader")]
    [InlineData("https://dev.azure.com/example/proof/_git/other%2Freader")]
    [InlineData("git@ssh.dev.azure.com:v3/other/proof/reader")]
    public async Task Join_ShouldRejectUnscopedTargets_WhenTheLocalOriginMatches(string remote)
    {
        using var scratch = new RunnerFixture();
        var home = Path.Join(scratch.Folder, "home");
        await Init(home, remote);
        var target = Pilot.Work.Map.Targets.Single() with { Remote = remote };
        var map = Pilot.Work.Map with { HomeRemote = remote, Targets = [target] };
        LocalFiles.Write(Path.Join(home, "studioflow", "projects", "pilot.json"), map);
        var files = new ProjectFiles(new LocalFiles(scratch.Folder));
        var register = new RegisterProject(files, new Checkout());

        await Assert.ThrowsAsync<FlowException>(() => register.Join(home, map.Key, [], default));

        Assert.Empty(files.List());
    }

    [Fact]
    public async Task Command_ShouldWithholdThePayload_WhenOutputExceedsTheLimit()
    {
        using var scratch = new RunnerFixture();
        var script = Path.Join(Directory.CreateDirectory(scratch.Folder).FullName, "output.cjs");
        await File.WriteAllTextAsync(script, "process.stdout.write('sample-only'.repeat(1600000));");
        var failure = await Assert.ThrowsAsync<FlowException>(() =>
            Command.Run("node", [script], scratch.Folder, default));

        Assert.Contains("too much output", failure.Message);
        Assert.DoesNotContain("sample-only", failure.Message);
    }

    [Theory]
    [InlineData("pass")]
    [InlineData("stream-only")]
    [InlineData("conflicting-output")]
    [InlineData("empty")]
    [InlineData("failed")]
    [InlineData("other-directory")]
    [InlineData("changed")]
    [InlineData("wrong-command")]
    [InlineData("wrong-shell")]
    public async Task FastGate_ShouldAcceptOnlyActualPassingTests_WhenObservingACommittedCheckout(string scenario)
    {
        using var f = new RunnerFixture();
        var queued = await f.Add();
        var path = queued.Worktree;
        await Init(path, queued.Remote, queued.Branch);
        var script = scenario == "failed" ? "throw Error('intentional')" : "";
        if (scenario != "empty")
        {
            await File.WriteAllTextAsync(Path.Join(path, "behavior.test.mjs"),
                "import test from 'node:test'; test('render',()=>{" + script + "});");
        }

        await Git(path, "add", ".");
        await Git(path, "commit", "--allow-empty", "-qm", "Candidate");
        f.Revision = await Git(path, "rev-parse", "HEAD");
        // Only Git inspection is used. No remote or credentials exist here.
        var repo = new DeliveryRepository(new Checkout(), null!, null!);
        f.LocalRevision = r => repo.CleanRevision(r, default);
        f.RunTest = async (run, onEvent) =>
        {
            var thread = run.Thread!.Value;
            string cwd = scenario == "other-directory" ? f.Folder : run.Worktree;
            string command = scenario == "wrong-command" ? "echo node --test" : "node --test";
            string shell = scenario == "wrong-shell" ? "pwsh.other" : "pwsh";
            var stream = new ActivityStream(thread, "turn-1", path);
            async Task Notify(bool done, CommandResult? result)
            {
                var data = JsonSerializer.SerializeToElement(new
                {
                    threadId = thread,
                    turnId = "turn-1",
                    item = new
                    {
                        id = "test-1",
                        type = "commandExecution",
                        cwd,
                        command = $"{shell} -Command '{command}'",
                        status = done ? "completed" : "inProgress",
                        exitCode = result?.Code,
                        aggregatedOutput = scenario == "stream-only" ? null : result?.Output
                    }
                });
                foreach (var item in stream.Receive(done ? "item/completed" : "item/started", data))
                {
                    await onEvent(item);
                }
            }
            await Notify(false, null);
            var result = await Command.Run("node", ["--test"], cwd, default);
            if (scenario is "stream-only" or "conflicting-output")
            {
                string output = scenario == "stream-only" ? result.Output : "# pass 0\n";
                foreach (string delta in output.Chunk(3).Select(chars => new string(chars)))
                {
                    var data = JsonSerializer.SerializeToElement(new { threadId = thread, turnId = "turn-1", itemId = "test-1", delta });
                    foreach (var item in stream.Receive("item/commandExecution/outputDelta", data))
                    {
                        await onEvent(item);
                    }
                }
            }
            if (scenario == "changed")
            {
                await Git(path, "commit", "--allow-empty", "-qm", "Changed while testing");
            }

            await Notify(true, result);
        };
        await f.Driver.Handle(queued.Id, default);
        var candidate = f.Runs.Get(queued.Id);
        if (scenario is "pass" or "stream-only")
        {
            Assert.True(candidate.LocalPassed, candidate.Message);
            Assert.Equal(f.Revision, candidate.Publication?.Revision);
            Assert.Equal(1, candidate.Tested?.Tests);
        }
        else
        {
            Assert.Equal(Stage.Blocked, candidate.Stage);
            Assert.Null(candidate.Publication);
        }
        Assert.Equal(0, f.Publications);
    }
}
