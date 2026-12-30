using System.Diagnostics;
using System.Text.Json;
using StudioFlow.Application.Boards;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Delivery.ControlRunner;
using StudioFlow.Application.Delivery.StoryHandoff;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;
using StudioFlow.Application.Projects.FinishSetup;
using StudioFlow.Infrastructure;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Processes;
using StudioFlow.Infrastructure.Storage;
using StudioFlow.Tests.Fixtures;
using StudioFlow.Web;

// Only this executable reads the test driver's local stdin. Never call Azure or a native model.
var data = Path.GetFullPath(args.Single());
if (!Path.GetFileName(data).StartsWith("studio-flow-smoke-", StringComparison.Ordinal))
{
    throw new ArgumentException("Supply the smoke test's temporary directory.");
}

var pilot = new Pilot();
pilot.Story = pilot.Story with
{
    PullRequests = [
    new PullRequest("reader", 34, "Already open", "active", Pilot.Remote + "/pullrequest/34")]
};
pilot.Data.Documents["PRD.md"] = "# Find a book\n\nCompare titles.\n\n<script>fetch('/never')</script>\n\n[unsafe](javascript:alert(1))";
pilot.Ready();
var extra = pilot.Story with { Id = 12, Title = "Wrap long titles", Criteria = "Show the full title and price at 375 px.", PullRequests = [] };
var checkpoint = pilot.Data.Shared!;
pilot.Data = pilot.Data with
{
    Shared = checkpoint with
    {
        Stories = [.. checkpoint.Stories, new(extra.Id, "app", Digest.Story(extra)),
            new(BrowserBoard.LinkedBug.Id, "app", Digest.Story(BrowserBoard.LinkedBug))]
    }
};
var feature = Path.Join(data, "home", "studioflow", "features", "10");
Directory.CreateDirectory(feature);
foreach (var (name, content) in pilot.Data.Documents)
{
    File.WriteAllText(Path.Join(feature, name), content);
}

LocalFiles.Write(Path.Join(feature, "checkpoint.json"), pilot.Data.Shared!);
LocalFiles.Write(Path.Join(feature, "cases.json"), pilot.Data.Cases);
// Seed a separate committed Feature to distinguish matching handoff proof from a moved PR.
var finished = Path.Join(data, "home", "studioflow", "features", "22");
Directory.CreateDirectory(finished);
foreach (var (name, content) in pilot.Data.Documents)
{
    File.WriteAllText(Path.Join(finished, name), content);
}

var delivered = pilot.Story with { Id = 23, Parent = 22, PullRequests = [] };
var handoff = checkpoint with
{
    Feature = 22,
    History = Workflow.Steps.Select(s => new Approval(s.Number, "Isolated handoff", pilot.Now)).ToArray(),
    Stories = [new(delivered.Id, "app", Digest.Story(delivered))],
    Deliveries = [new(delivered.Id, "reader", 35, new string('c', 40), "node --test", pilot.Now)]
};
LocalFiles.Write(Path.Join(finished, "checkpoint.json"), handoff.Validate("pilot", 22));
LocalFiles.Write(Path.Join(data, "home", "studioflow", "projects", "pilot.json"), Pilot.Work.Map);
File.WriteAllText(Path.Join(data, "home", "studioflow", "workflow.md"), "Test with node --test.");
using var driver = new RunnerFixture(Path.Join(data, "local"));
driver.Pilot.Story = extra;
driver.Pilot.Ready();
driver.Models = (await new TestModels(data).List(default)).Models;
var board = new BrowserBoard(pilot, data, driver.Pilot, delivered);
var peer = new SetupChannel(data);
peer.Prepare();
var setup = new SetupCodex(peer.Folder, driver.Folder, int.Parse(Environment.GetEnvironmentVariable("STUDIOFLOW_PORT")!),
    link =>
    {
        File.AppendAllText(Path.Join(data, "bootstrap-requests"), link + Environment.NewLine);
        return !File.Exists(Path.Join(data, "no-desktop"));
    },
    () =>
    {
        peer.Installed = File.Exists(Path.Join(data, "plugin-installed"));
        peer.Connected = !File.Exists(Path.Join(data, "no-desktop"));
        return peer;
    });
var launcher = new BrowserRunner(driver);
using var studio = new Studio(driver.Folder, board, codexModels: new TestModels(data),
    setup: setup, access: new PreviewAccess(), runnerStart: launcher, buildPolicies: new FixturePolicies());
var app = LocalWeb.Build(["--Kestrel:Endpoints:Unrelated:Url=http://127.0.0.1:0"], () => studio);
await app.StartAsync();
if (!app.Urls.SequenceEqual([$"http://127.0.0.1:{Environment.GetEnvironmentVariable("STUDIOFLOW_PORT")}"]))
{
    throw new InvalidOperationException("Only the selected loopback port may serve Studio Flow.");
}

// Run the same helper as the installed skill. Only the site can see the fixture's App Server peer.
async Task FromWorkspace(Guid? id, ProjectChoice? choice)
{
    var start = new ProcessStartInfo(BootstrapChat.Host(peer.Folder))
    {
        WorkingDirectory = peer.Folder,
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };
    start.Environment["STUDIOFLOW_DATA"] = driver.Folder;
    start.Environment["CODEX_THREAD_ID"] = peer.Thread.ToString("D");
    start.Environment["PATH"] = "";
    start.ArgumentList.Add(BootstrapChat.Helper(peer.Folder)!);
    start.ArgumentList.Add(id.HasValue ? "setup-link" : "setup-review");
    if (id.HasValue)
    {
        start.ArgumentList.Add(id.Value.ToString("N"));
    }

    using var helper = Process.Start(start)!;
    if (choice is not null)
    {
        await helper.StandardInput.WriteAsync(JsonSerializer.Serialize(choice, LocalFiles.Json));
    }

    helper.StandardInput.Close();
    var output = helper.StandardOutput.ReadToEndAsync();
    var error = helper.StandardError.ReadToEndAsync();
    await helper.WaitForExitAsync();
    var reply = await output;
    if (helper.ExitCode != 0 || !reply.Contains("Nothing has been registered", StringComparison.Ordinal) ||
        id.HasValue && !reply.Contains("--tenant", StringComparison.Ordinal) ||
        File.Exists(studio.SetupRequests!.Inbox))
    {
        throw new InvalidOperationException($"Setup helper {helper.ExitCode}. {await error}");
    }
}
ControlRunner.Session? queueOwner = null;
using var pulse = new PeriodicTimer(TimeSpan.FromSeconds(3));
var heartbeat = Task.Run(async () =>
{
    while (await pulse.WaitForNextTickAsync())
    {
        try
        {
            queueOwner?.Tick(false, false, false);
        }
        catch (FlowException) { /* A test replaced the fixture lease. */ }
    }
});
try
{
    // The page queues through the real Razor handler. Only the native session,
    // PR, time and board are controlled by the disposable host.
    while (await Console.In.ReadLineAsync() is string command)
    {
        if (command == "send-draft")
        {
            // Only the browser harness can simulate the user pressing Enter and answering.
            var draft = (await studio.Bootstrap.Handle(SetupAction.Check, default)).Draft
                ?? throw new InvalidOperationException("Missing unsent draft");
            if (peer.Calls.Any(c => c.Method is not ("account/read" or "skills/list" or "thread/read" or "thread/turns/list")))
            {
                throw new InvalidOperationException("Setup attempted a command or turn.");
            }

            peer.Source = "vscode";
            peer.Sent(draft.Invocation + "\n");
            peer.Preview = draft.Invocation;
            await FromWorkspace(draft.Id, null);
            await FromWorkspace(draft.Id, null);
            Console.WriteLine("Saved send-draft");
            continue;
        }
        if (command is "preview" or "preview-many" or "preview-team")
        {
            var folders = new Dictionary<string, string> { ["web"] = Path.Join(data, "web"), ["api"] = Path.Join(data, "api") };
            ProjectChoice choice = command switch
            {
                "preview" => new("guided", Path.Join(data, "guided"), "Guided project", Pilot.Scope with { Iteration = "*" }),
                "preview-many" => new("catalogue", Path.Join(data, "tracking"), "Catalogue", Pilot.Scope with { Iteration = "*" }, folders),
                _ => new("team", Path.Join(data, "second"), Code: folders, Join: true)
            };
            await FromWorkspace(null, choice);
            Console.WriteLine($"Saved {command}");
            continue;
        }
        if (command is "setup-policies" or "setup-verify" or "setup-verify-pilot")
        {
            // No real sign-in. Replace only remote PR policy reads. Checks run on disk.
            var key = command == "setup-verify-pilot" ? "pilot" : "guided";
            if (command == "setup-policies")
            {
                await studio.Setup.Policies(key, "app", default);
            }
            else
            {
                await studio.Setup.Verify(key, "app", studio.Setup.Status(key).Stamp, ["node --test"], default);
            }

            Console.WriteLine($"Saved {command}");
            continue;
        }
        if (command == "reject-model")
        {
            var attempt = driver.Runs.List().Single(r => r.Story == 18 && r.Stage == Stage.Queued);
            driver.Runs.Update(attempt.Id, r => r with
            {
                Stage = Stage.Blocked,
                ModelTurns = 1,
                Message = "{\"error\":{\"code\":\"model_not_found\"}}"
            });
            continue;
        }
        if (command == "runner-allow-queue")
        {
            queueOwner ??= studio.Runner.Open(Environment.ProcessId, null);
            var status = studio.Runner.Status();
            if (status.Mode == RunnerMode.Running)
            {
                studio.Runner.Request("pause", status.Version);
            }

            queueOwner.Tick(false, false, false);
            continue;
        }
        if (command == "runner-offline")
        {
            Interlocked.Exchange(ref queueOwner, null)?.Dispose();
            continue;
        }
        if (command == "runner-connect")
        {
            // Claim a real slot in the fixture. Never launch Codex or an actual runner over queued data.
            using var owner = studio.Runner.Open(Environment.ProcessId, launcher.Reservation);
            var claim = owner.Tick(false, false, false);
            if (claim.Start is not Guid id || driver.Runs.Get(id).Story != 18)
            {
                throw new InvalidOperationException("Expected story 18.");
            }

            driver.Runs.Update(id, r => r with { Stage = Stage.Driving, Thread = driver.Original, ModelTurns = 1, ActiveTurn = "turn-1" });
            if (await Console.In.ReadLineAsync() != "runner-stale")
            {
                throw new InvalidOperationException("Expected stale status.");
            }

            driver.Runs.Beat(driver.Runs.Heartbeat()! with { At = DateTimeOffset.UnixEpoch });
            if (await Console.In.ReadLineAsync() != "runner-exit")
            {
                throw new InvalidOperationException("Expected fixture exit.");
            }

            driver.Runs.Update(id, r => r with { Stage = Stage.Closed, CodexReport = DeliveryReport.Ready, ActiveTurn = null });
            continue;
        }
        var ticket = driver.Runs.List().Single(r => r.Story == extra.Id);
        driver.Pilot.Now = driver.Pilot.Now < ticket.Created ? ticket.Created : driver.Pilot.Now;
        switch (command)
        {
            case "prepare" or "publish":
                await driver.Driver.Handle(ticket.Id, default);
                break;
            case "fix":
                driver.Revision = new string('c', 40);
                await driver.Deliver(ticket.Id);
                break;
            default:
                driver.Page = command switch
                {
                    "pending" => driver.Current(CheckState.Pending),
                    "failed" => driver.Current(CheckState.Failed),
                    "stale" => driver.Current(CheckState.Stale),
                    "review" => driver.Current(reviewed: false),
                    "missing-demo" => driver.Current(demo: null),
                    "verified" => driver.Current(),
                    _ => throw new InvalidOperationException("Unknown fixture event.")
                };
                driver.Advance();
                await driver.Watch.Poll(default);
                break;
        }
        if (driver.Writes.Moves != (command == "verified" || ticket.Handoff is not null ? 1 : 0) || driver.Writes.Comments.Count != 0)
        {
            throw new InvalidOperationException("Unexpected board effect.");
        }
    }
}
finally
{
    pulse.Dispose();
    await heartbeat;
    queueOwner?.Dispose();
    await app.StopAsync();
}

// Exercise the real sibling process only before any test work is queued.
internal sealed class BrowserRunner(RunnerFixture fixture) : IRunnerStart
{
    public Guid? Reservation { get; private set; }
    public void Start(Guid reservation)
    {
        var runs = fixture.Runs.List();
        if (runs.Count == 0)
        {
            new LocalRunnerStart(new LocalFiles(fixture.Folder)).Start(reservation);
        }
        else if (runs.Any(r => r.Story == 18 && r.Stage == Stage.Queued))
        {
            Reservation = reservation;
        }
        else
        {
            throw new InvalidOperationException("Smoke runner needs an empty queue.");
        }
    }
}

internal sealed class TestModels(string root) : ICodexModels
{
    public Task<CodexCatalog> List(CancellationToken ct)
    {
        if (File.Exists(Path.Join(root, "catalog-offline")))
        {
            throw new FlowException("Model list unavailable. Check Codex and retry.");
        }

        return Task.FromResult(new CodexCatalog([new("alpha", "Alpha", ["high", "persistent"]),
            new("beta", "Beta", ["medium", "high"])], new ReviewChoices(!File.Exists(Path.Join(root, "no-auto")), ["alpha"])));
    }
}

internal sealed class BrowserBoard(Pilot pilot, string root, Pilot delivery, Ticket delivered) : ITeamBoard, IStoryUpdates
{
    private bool Has(string flag) => File.Exists(Path.Join(root, flag));
    private Ticket CurrentStory => Has("rework") ? pilot.Story with { Column = "Sign Off", Rev = 2 } : pilot.Story;
    private Ticket Standalone => new(18, Has("moved-to-build") ? 2 : 1, "User Story", "Show the author", "Active",
        Has("before-build") && !Has("moved-to-build") ? "Backlog" : "Build", "proof", "sprint",
        null, [], [], [], Has("empty-criteria") ? "<p><br></p>" : "Show the author below each title.")
    { Tags = Has("unassigned") ? null : "studio:pilot" };
    private Ticket Existing => Standalone with { Id = 21, Parent = 8, Column = "Backlog" };
    private static Ticket Bug => new(17, 1, "Bug", "Price disappears on small screens", "Committed", "Build",
        "proof", "sprint", null, [], [], [], "The price stays visible at 375 px.")
    { Tags = "studio:pilot" };
    public static Ticket LinkedBug => Bug with { Id = 13, Title = "Keep the price with the title", Parent = 10, Tags = null };
    private BoardDefinition Definition => Pilot.Board with
    {
        Columns = [new(Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"), "Backlog", "Active"), .. Pilot.Board.Columns
            .Select(c => c with { BugState = Has("bugs") && c.Name is "Build" or "Validate" ? "Committed" : null })]
    };

    public Task ToBuild(Scope scope, Position current, CancellationToken ct)
    {
        if (current.Story is not { Id: 18, Rev: 1, Column: "Backlog" } || scope.Project != "proof" ||
            !Has("before-build") || Has("moved-to-build"))
        {
            throw new InvalidOperationException("Unexpected Build move.");
        }
        return File.WriteAllTextAsync(Path.Combine(root, "moved-to-build"), "18", ct);
    }

    public Task ToValidate(Scope scope, Position current, CancellationToken ct) => throw new InvalidOperationException();
    public Task<bool> HasComment(Scope scope, int story, string marker, CancellationToken ct) => throw new InvalidOperationException();
    public Task Comment(Scope scope, int story, int rev, string marker, string message, string link, CancellationToken ct) =>
        throw new InvalidOperationException();

    public Task<Snapshot> Read(Scope scope, CancellationToken ct)
    {
        if (Has("unavailable"))
        {
            throw new FlowException("Access denied. Check the selected tenant.");
        }

        if (Has("finished"))
        {
            var pr = new PullRequest("reader", 35, "Review filtering", "active", Pilot.Remote + "/pullrequest/35",
                new string(Has("mismatch") ? 'f' : 'c', 40));
            return Task.FromResult(new Snapshot(Pilot.Board, [pilot.Feature with { Id = 22 },
                delivered with { PullRequests = [pr] }], DateTimeOffset.UtcNow));
        }
        var other = pilot.Feature with { Id = 8, Title = "Gather requirements and confirm the starting step with the whole product team", Attachments = [] };
        Ticket[] bugs = Has("bugs") ? [Bug, LinkedBug] : [Bug];
        Ticket[] stories = Has("standalone")
            ? [Standalone, Standalone with { Id = 19, Title = "Search by author", Column = "Refinement" }]
            : [];
        if (Has("existing"))
        {
            stories = [.. stories, Existing];
        }
        var definition = Has("filter-options") ? Definition with
        {
            TeamAreas = ["proof", @"proof\library"],
            TeamIterations = ["sprint", "next"],
            Area = scope.Area,
            Iteration = scope.Iteration == "@current" ? "sprint" : scope.Iteration
        } : Definition;
        return Task.FromResult(new Snapshot(definition, Has("empty") ? [] : [pilot.Feature, CurrentStory, delivery.Story, .. bugs, other, .. stories],
            DateTimeOffset.UtcNow));
    }

    public Task<Position> Position(Scope scope, int id, CancellationToken ct)
    {
        var ticket = id switch
        {
            8 when Has("existing") => pilot.Feature with { Id = 8 },
            21 when Has("existing") => Existing,
            10 => pilot.Feature,
            12 => delivery.Story,
            13 when Has("bugs") => LinkedBug,
            17 => Bug,
            18 when Has("standalone") => Standalone,
            _ => Has("moved") ? pilot.Story with { Column = "Refinement" } : CurrentStory
        };
        return Task.FromResult(new Position(Definition, ticket, DateTimeOffset.UtcNow, Has("unavailable")));
    }

    public Task<bool> VerifyCase(Scope scope, int id, CaseDraft expected, CancellationToken ct) =>
        pilot.VerifyCase(scope, id, expected, ct);
    public Task<string> AttachmentHash(Scope scope, Attachment attachment, CancellationToken ct) =>
        pilot.AttachmentHash(scope, attachment, ct);
}

internal sealed class FixturePolicies : IBuildPolicies
{
    public Task<int[]> Required(Scope scope, Target target, CancellationToken ct) =>
        Task.FromResult<int[]>(target.Delivery?.Builds == "42" ? [42] : []);
}

internal sealed class PreviewAccess : ISetupAccess
{
    public Task<SetupProof> Inspect(Scope scope, string[] remotes, CancellationToken ct)
    {
        if ((scope != (Pilot.Scope with { RequireProjectTag = true }) && scope != (Pilot.Scope with { Iteration = "*" })) ||
            remotes.Any(r => r != Pilot.Remote && r != Pilot.Scope.Url + "/_git/web" && r != Pilot.Scope.Url + "/_git/api"))
        {
            throw new InvalidOperationException("Unexpected test scope.");
        }

        return Task.FromResult(new SetupProof("Pilot developer", "known", remotes.ToDictionary(r => r, _ => "main")));
    }
}
