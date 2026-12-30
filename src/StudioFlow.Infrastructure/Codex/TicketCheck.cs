using System.Security.Cryptography;
using StudioFlow.Application.Delivery.WorkInCodex;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Git;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Codex;

// Called by Codex as a normal, visible command in the approved ticket. Never called by a hook or the runner.
public static partial class CompletionHook
{
    private sealed record Result(string Revision, int Count, string[] Tracked, string Digest)
    {
        public bool Current(string folder)
        {
            var head = LocalFiles.ReadText(LocalFiles.Under(folder, ".git/HEAD")).Trim();
            if (head.StartsWith("ref: refs/heads/", StringComparison.Ordinal))
            {
                head = LocalFiles.ReadText(LocalFiles.Under(folder, ".git/" + head[5..])).Trim();
            }

            return head == Revision && Snapshot(folder, Tracked) == Digest;
        }
    }

    // Re-read only the checked files. Never run Git, repository filters or test code from Stop.
    private static string Snapshot(string folder, string[] paths)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in paths)
        {
            using var stream = File.OpenRead(LocalFiles.Under(folder, path));
            hash.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static async Task<string> Check(Studio app, Guid thread, StoryDraft story, string command, CancellationToken ct)
    {
        var location = Location(app.Files, thread);
        var session = LocalFiles.Optional<Session>(location);
        var project = app.Projects.Get(story.Project);
        if (session?.Story != story || !Enabled(project, story.Target) || session.Settings != Settings(project))
        {
            throw new FlowException("Check the selected ticket and the approved hook in the original local Codex conversation.");
        }

        var target = project.Map.Targets.Single(t => t.Name == story.Target);
        if (target.Validate != command)
        {
            throw new FlowException("Use the exact approved fast command in Project Setup.");
        }

        var ready = await app.Readiness.Handle(project, story.Target, ct);
        if (!ready.Ready)
        {
            throw new FlowException(ready.Message);
        }

        var folder = project.TargetPath(target.Name);

        async Task<string> Head()
        {
            var status = (await Checkout.Run(folder, ct, "status", "--porcelain")).Require("Check the approved checkout.");
            if (status.Length > 0)
            {
                throw new FlowException("Review the remaining local changes before checking the final commit.");
            }

            return (await Checkout.Run(folder, ct, "rev-parse", "--verify", "HEAD")).Require("Check this ticket’s local commit.");
        }

        var revision = await Head();
        if (session.Passed is { Count: > 0 } last && last.Revision == revision && last.Current(folder))
        {
            return $"Fast check already passed on {revision} ({last.Count} passing).";
        }

        var pending = session with { Passed = null, Failed = true };
        LocalFiles.Write(location, pending);
        var tracked = (await Checkout.Run(folder, ct, "ls-files", "-z")).Require("Check the tracked files.")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (tracked.Length == 0)
        {
            throw new FlowException("No tracked files in this checkout.");
        }

        var before = Snapshot(folder, tracked);
        var count = await RepoChecks.Test(folder, target.Validate, ct);
        var result = new Result(revision, count, tracked, before);
        if (revision != await Head() || !result.Current(folder) || Settings(app.Projects.Get(story.Project)) != session.Settings ||
            LocalFiles.Read<Session>(location) != pending)
        {
            throw new FlowException("This ticket or its checkout changed. Review it before retrying the fast check.");
        }

        LocalFiles.Write(location, session with { Passed = result, Failed = false });
        return $"Fast check passed on {revision} ({count} passing).";
    }
}
