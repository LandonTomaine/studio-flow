using System.Text.Json;
using StudioFlow.Application.Boards.CheckPosition;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.BootstrapProject;
using StudioFlow.Infrastructure;
using StudioFlow.Infrastructure.Azure;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Storage;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
try
{
    if (args is ["completion-hook", var data] && Console.IsInputRedirected)
    {
        using var input = await JsonDocument.ParseAsync(Console.OpenStandardInput(), cancellationToken: stop.Token);
        Console.WriteLine(JsonSerializer.Serialize(CompletionHook.Respond(data, input.RootElement)));
        return 0;
    }
    // Bootstrap never initializes writable application storage in the Codex sandbox.
    if (args is ["setup-link", var reference] && Guid.TryParseExact(reference, "N", out var draft))
    {
        await SetupHandoff.Submit(draft, null, stop.Token);
        Console.WriteLine("This conversation is linked. Nothing has been registered.");
        Console.WriteLine("Confirm the account and Azure directory. For Azure DevOps reads, try the existing session with " +
            $"az account get-access-token --tenant <confirmed directory> --resource {AzureCli.Resource}. " +
            "Capture the result privately and verify the tenant. Never print tokens or change defaults. " +
            "A different CLI default alone does not require sign-in.");
        return 0;
    }
    if (args is ["setup-review"])
    {
        if (!Console.IsInputRedirected)
        {
            throw new FlowException("Confirm your choices in the setup conversation.");
        }

        var buffer = new char[16_385];
        int length = await Console.In.ReadBlockAsync(buffer.AsMemory(), stop.Token);
        ProjectChoice? choice;
        try
        {
            choice = length < buffer.Length ? JsonSerializer.Deserialize<ProjectChoice>(new string(buffer, 0, length), LocalFiles.Json) : null;
        }
        catch (JsonException)
        {
            choice = null;
        }
        if (choice is null)
        {
            throw new FlowException("Check the project name, repository and board choices in Codex.");
        }

        await SetupHandoff.Submit(null, choice, stop.Token);
        Console.WriteLine("Review the project in Studio Flow. Nothing has been registered or published.");
        return 0;
    }
    if (args is ["setup-link" or "setup-review", ..])
    {
        throw new FlowException("Use the setup details from the original Codex conversation.");
    }

    using var app = new Studio();
    var result = await Execute(args, app, stop.Token);
    Console.WriteLine(result is string message ? message : JsonSerializer.Serialize(result, new JsonSerializerOptions(LocalFiles.Json) { IgnoreReadOnlyProperties = false }));
    return 0;
}
catch (FlowException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}
catch (OperationCanceledException)
{
    return 130;
}
catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or FormatException or OverflowException)
{
    Console.Error.WriteLine("Check command arguments, file access and project configuration.");
    return 2;
}

static async Task<object> Execute(string[] a, Studio app, CancellationToken ct)
{
    if (a is [] or ["help"] or ["--help"])
    {
        return Help();
    }

    if (a is ["project-setup", var selected, .. var action])
    {
        if (app.ProductFolder is not { } root || Path.GetRelativePath(root, Environment.CurrentDirectory) != ".")
        {
            throw new FlowException("Open the Studio Flow app folder shown in Setup.");
        }

        return await ProjectCommands.Run(app.Setup, selected, action, ct);
    }
    if (a is ["ticket-check", var registration, var repo, var parent, var selectedStory, var command, .. var extra] &&
        extra is [] or ["bug"] &&
        (parent == "-" || int.TryParse(parent, out var featureId) && featureId > 0) && int.TryParse(selectedStory, out var storyId) && storyId > 0 &&
        app.ProductFolder is { } workspace && Path.GetRelativePath(workspace, Environment.CurrentDirectory) == "." &&
        Guid.TryParseExact(Environment.GetEnvironmentVariable("CODEX_THREAD_ID"), "D", out var session))
    {
        return await CompletionHook.Check(app, session, new(registration, parent == "-" ? null : int.Parse(parent), storyId, repo)
        { Type = extra.Length == 1 ? "Bug" : "User Story" }, command, ct);
    }

    if (a is ["list"])
    {
        return app.Projects.List().Select(w => new { w.Key, w.Map.Name, w.Home });
    }

    if (a is ["join", var path, var key, .. var paths])
    {
        return await app.Register.Join(Path.GetFullPath(path), key, Pairs(paths), ct);
    }

    if (a.Length < 2)
    {
        throw new FlowException(Help());
    }

    var project = app.Projects.Get(a[1]);
    if (a is ["board", _])
    {
        var board = await app.Board.Handle(project, true, ct);
        if (!board.Connected)
        {
            throw new FlowException(board.Error!);
        }

        return new
        {
            board.Snapshot!.At,
            board.Snapshot.Definition,
            Items = board.Tickets.Select(i => new { i.Id, i.Type, i.Title, i.State, i.Column, i.Parent })
        };
    }
    if (a is ["ready", _, var target])
    {
        return await app.Readiness.Handle(project, target, ct);
    }

    if (a is ["publish-demo", _, var feature, var workItem, var file, .. var review] &&
        (review.Length == 0 || review.Length == 3 && int.TryParse(review[1], out var prId) && prId > 0) &&
        (feature == "-" || int.TryParse(feature, out var parentId) && parentId > 0) &&
        int.TryParse(workItem, out var numberId) && numberId > 0)
    {
        return await app.PublishDemo.Handle(project, feature == "-" ? null : int.Parse(feature), numberId,
            Environment.CurrentDirectory, file, ct,
            review.Length == 0 ? null : new(review[0], int.Parse(review[1]), review[2]));
    }

    if (a is ["position", _, var positionParent, var item, .. var mode] && mode is [] or ["draft"] &&
        (positionParent == "-" || int.TryParse(positionParent, out var parentNumber) && parentNumber > 0) &&
        int.TryParse(item, out var itemNumber) && itemNumber > 0)
    {
        var use = mode.Length == 0 ? TicketUse.Delivery : TicketUse.Queue;
        var check = await app.Position.Handle(project, positionParent == "-" ? null : int.Parse(positionParent), itemNumber, ct, use);
        return new { check.Allowed, check.Message, check.Verified?.Rev, check.Verified?.Type };
    }
    if (a.Length < 3 || !int.TryParse(a[2], out var id) || id <= 0)
    {
        throw new FlowException(Help());
    }

    switch (a)
    {
        case ["status", _, _]:
            var view = await app.Feature.Handle(project, id, ct);
            return new
            {
                id,
                view.Step,
                view.Status,
                view.Git,
                view.Shared,
                view.Changed,
                view.VerifiedThrough,
                view.Files.Activity,
                view.Files.Pending,
                view.Files.Shared?.History,
                view.Files.Shared?.Artifacts,
                view.Files.Shared?.Stories,
                view.Files.Shared?.Cases,
                view.Files.Shared?.Deliveries,
                Drafts = view.Files.Cases.Select(c => new
                {
                    c.Key,
                    c.Title,
                    c.Steps,
                    c.Expected,
                    c.ExistingId,
                    c.Fingerprint,
                    Selected = view.Files.Selected.Contains(c.Fingerprint),
                    Decision = view.Decision(c)
                })
            };
        case ["activity", _, _, var message]:
            app.Features.Activity(project, id, message);
            return "Local activity updated.";
        case ["check-delivery", _, _, var child, var number, var revision, .. var tests] when id > 0 &&
            int.TryParse(child, out var ticket) && ticket > 0 && int.TryParse(number, out var pr) && pr > 0:
            return await app.CheckDelivery.Handle(project, id, ticket, pr, revision, Environment.CurrentDirectory, tests, ct);
        case ["approve", _, _, var through, var evidence, .. var options]:
            var values = Pairs(options);
            var covered = values.Remove("covers", out var range) ? range.Split(',') : null;
            var tickets = values.Where(p => p.Key.StartsWith("story:")).ToDictionary(x => int.Parse(x.Key[6..]), x => x.Value);
            var cases = values.Where(p => p.Key.StartsWith("case:")).ToDictionary(x => x.Key[5..], x => x.Value);
            if (values.Count != tickets.Count + cases.Count)
            {
                throw new FlowException(Help());
            }

            return await app.Approve.Handle(project, id, new(through, evidence, tickets, cases, covered), ct);
        case ["prepare", _, _, .. var publications]:
            return await app.Prepare.Handle(project, id, Pairs(publications).ToDictionary(x => x.Key, x => int.Parse(x.Value)), ct);
        default:
            throw new FlowException(Help());
    }
}

static Dictionary<string, string> Pairs(string[] input)
{
    var result = new Dictionary<string, string>();
    foreach (var option in input)
    {
        if (option.Split('=', 2) is not [var key, var value] || string.IsNullOrWhiteSpace(value) || !result.TryAdd(key, value))
        {
            throw new FlowException("Use distinct name=value arguments.");
        }
    }
    return result;
}

static string Help() => """
    Studio Flow
      list
      join HOME KEY [TARGET=PATH ...]
      board KEY
      project-setup KEY    Read the current step. See the Finish setup skill for confirmed decisions.
      ready KEY TARGET
      ticket-check KEY TARGET FEATURE STORY "FAST COMMAND" [bug]    Run from the app folder in the opted-in ticket conversation.
      status KEY FEATURE
      activity KEY FEATURE "short summary"
      position KEY FEATURE STORY [draft]    Check a draft before Build without moving the ticket.
      publish-demo KEY FEATURE STORY FILE [TARGET PR COMMIT]    Optional. Use - for no Feature. Attach a reviewed demo to the PR and link the ticket, or attach only to the ticket.
      check-delivery KEY FEATURE STORY PR COMMIT "FAST COMMAND" ["FULL COMMAND"]    Run from the ticket checkout.
      approve KEY FEATURE THROUGH "human decision reference" [covers=1.1,1.2] [story:ID=TARGET ...] [case:KEY=HASH ...]
      prepare KEY FEATURE [CASE_KEY=PUBLISHED_ID ...]
    Approve only the reviewed step and exact drafts. Codex handles publishing, commits and pushes.
    """;
