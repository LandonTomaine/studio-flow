using StudioFlow.Application.Projects;

namespace StudioFlow.Application.Delivery.DriveRun;

public sealed partial class DriveRun
{
    private async Task Observe(Guid id, AgentEvent evt, Dictionary<string, (string Command, string? Revision)> starts, CancellationToken ct)
    {
        var current = runs.Get(id);
        bool fast = !current.CodexDelivery && evt.Command is not null && Matches(evt.Command, current.Validate);
        bool full = !current.CodexDelivery && !fast && evt.Command is not null && current.Policy?.Plan.Full is string command && Matches(evt.Command, command);
        var run = runs.Update(id, prior =>
        {
            // A new validation attempt supersedes the earlier result even if
            // the runner exits before seeing its completion.
            if (evt.Kind == "Command" && evt.Item is not null)
            {
                if (fast)
                {
                    prior = prior with { Tested = null, ReviewedWithFreshTest = false };
                }

                if (full)
                {
                    prior = prior with { FullTest = null };
                }
            }
            if (evt.Kind == "Turn" && !string.IsNullOrWhiteSpace(evt.Turn))
            {
                if (prior.ActiveTurn == evt.Turn)
                {
                    return prior;
                }

                if (prior.ActiveTurn is not null)
                {
                    throw new FlowException("Unexpected second turn. Check the original conversation.");
                }

                prior = prior with { ActiveTurn = evt.Turn, ModelTurns = prior.ModelTurns + 1 };
            }
            if (prior.CodexDelivery && evt.Kind == "Delivery report" && evt.Turn == prior.ActiveTurn &&
                Enum.TryParse<DeliveryReport>(evt.Text, out var report) && Enum.IsDefined(report))
            {
                prior = prior with { CodexReport = report };
            }

            if (evt.Kind == "Permission requested")
            {
                prior = prior with { AwaitingPermission = true };
            }

            if (evt.Kind == "Permission answered")
            {
                prior = prior with { AwaitingPermission = false };
            }
            // Save the stop before requesting interruption. A crash between the
            // review and turn/completed must not start another execution.
            if (evt.Kind == "Permission" || (evt.Kind is "Permission answered" or "Native review" && evt.Passed == false))
            {
                prior = prior with { PermissionStopped = true };
            }

            if (evt.Kind == "Native review" && evt.Passed.HasValue)
            {
                prior = evt.Passed.Value ? prior with { NativeApprovals = prior.NativeApprovals + 1 }
                    : prior with { NativeReviewStops = prior.NativeReviewStops + 1 };
            }

            return prior.ActiveTurn is { } turn && evt.Item is { Length: > 0 } item && item != "?"
                && evt.Kind is "Command" or "Output" or "Command status"
                ? prior.NoteCommand(Now, Features.Digest.Of(turn, item), evt.Kind, evt.Text)
                : prior.Note(Now, evt.Kind, evt.Text);
        });
        if (evt.Item is null || evt.Command is null || !(fast || full))
        {
            return;
        }

        string name = fast ? run.Validate : run.Policy!.Plan.Full!;
        if (evt.Kind == "Command")
        {
            string? revision = await repository.CleanRevision(run, ct);
            if (starts.Count != 0)
            {
                foreach (var key in starts.Keys.ToArray())
                {
                    starts[key] = (starts[key].Command, null);
                }

                revision = null;
            }
            // The expensive fallback is meaningful only after the fast gate.
            if (full && (!run.FastPassed || run.Head != revision))
            {
                revision = null;
            }

            starts[evt.Item] = (evt.Command, revision);
            return;
        }
        if (evt.Kind != "Command status" || !evt.Passed.HasValue)
        {
            return;
        }

        var after = await repository.CleanRevision(run, ct);
        if (!starts.Remove(evt.Item, out var before) || starts.Count != 0 || before.Command != evt.Command ||
            string.IsNullOrEmpty(after) || after != before.Revision || run.ActiveTurn is null)
        {
            runs.Update(id, r => (r with { Tested = null, FullTest = null })
                .Note(Now, "Validation", "Could not verify one standalone command at the clean committed revision. Run fast checks first."));
            return;
        }
        bool passed = evt.Passed.Value && (run.Policy is null || evt.Tests > 0);
        var validation = new Validation(name, after, Now, passed) { Turn = run.ActiveTurn, Tests = evt.Tests };
        var result = passed ? "passed" : evt.Passed.Value ? "no positive test count" : "failed";
        runs.Update(id, r => (r with
        {
            Tested = fast ? validation : r.Tested,
            FullTest = full ? validation : r.FullTest,
            Head = after
        }).Note(Now, "Validation", $"{name} · {result} at {after[..7]}."));
    }

    internal static bool Matches(string command, string validation)
    {
        var raw = command.Trim();
        if (raw == validation)
        {
            return true;
        }
        // App Server represents a single command with a shell wrapper. Do not
        // count a substring, an echo or a chained command as validation.
        foreach (string marker in new[] { " -Command ", " -c ", " -lc ", " /c " })
        {
            int offset = raw.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (offset <= 0)
            {
                continue;
            }

            string token = raw[..offset];
            bool quoted = token.Length > 2 && token[0] is '"' or '\'' && token[^1] == token[0];
            if (quoted)
            {
                token = token[1..^1];
            }

            if (token.IndexOfAny(['"', '\'', '&', ';', '|', '$', '<', '>', '\n', '\r']) >= 0 ||
                !quoted && token.Any(char.IsWhiteSpace))
            {
                return false;
            }

            var shell = Path.GetFileName(token.Replace('\\', '/')).ToLowerInvariant();
            if (shell.EndsWith(".exe", StringComparison.Ordinal))
            {
                shell = shell[..^4];
            }

            var option = marker.Trim().ToLowerInvariant();
            if (!(shell is "powershell" or "pwsh" && option == "-command" ||
                shell is "bash" or "sh" or "zsh" && option is "-c" or "-lc" || shell == "cmd" && option == "/c"))
            {
                return false;
            }

            var arg = raw[(offset + marker.Length)..];
            return arg == validation || arg == "'" + validation + "'" || arg == "\"" + validation + "\"";
        }
        return false;
    }

    private async Task RecoverHold(Run run, CancellationToken ct)
    {
        if (run.Thread is null)
        {
            MarkHold(run.Id, run.ActiveTurn is null);
            return;
        }
        await using var session = conversations.Create();
        var info = await session.Connect(run, ct);
        await ConfirmHold(run, info, session, ct);
    }

    private async Task ConfirmHold(Run run, ThreadInfo info, IConversation session, CancellationToken ct)
    {
        if (info.Id != run.Thread)
        {
            MarkHold(run.Id, false);
            return;
        }
        if (!info.Busy)
        {
            var terminal = info.Status is "completed" or "failed" or "interrupted" or "cancelled";
            var confirmed = run.CodexDelivery
                ? terminal && info.Ours && info.LastTurn is not null && (run.ActiveTurn is null || run.ActiveTurn == info.LastTurn)
                : terminal || info.Status is null;
            MarkHold(run.Id, confirmed);
            return;
        }
        if (info.Ours && info.LastTurn is not null && info.LastTurn == run.ActiveTurn)
        {
            var confirmed = await session.Interrupt(info.Id, info.LastTurn, ct);
            MarkHold(run.Id, confirmed);
            return;
        }
        MarkHold(run.Id, false);
    }

    private void MarkHold(Guid id, bool stopped) => runs.Update(id, r =>
    {
        string message = stopped ? "Runner turn stopped. Manual hold is active."
            : "Interruption not confirmed. Manual hold is active. Check the original thread.";
        return (r with
        {
            Stage = Stage.Blocked,
            AwaitingPermission = false,
            Message = message,
            Interruption = stopped ? Interruption.Confirmed : Interruption.Failed,
            ActiveTurn = stopped ? null : r.ActiveTurn,
            LastTurn = stopped ? r.ActiveTurn ?? r.LastTurn : r.LastTurn,
            Dispatch = stopped ? null : r.Dispatch
        }).Note(Now, "Control", message);
    });
}
