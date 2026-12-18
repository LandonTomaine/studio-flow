using System.Text.Json;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.RegisterProject;
using StudioFlow.Infrastructure.Processes;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Git;

public sealed class Checkout : ICheckout
{
    public static Task<CommandResult> Run(string path, CancellationToken ct, params string[] args) =>
        Command.Run("git", args, path, ct);

    public async Task<string> Origin(string path, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path) ||
            (!Directory.Exists(Path.Combine(path, ".git")) && !File.Exists(Path.Combine(path, ".git"))))
        {
            throw new FlowException("Choose the absolute path of a Git checkout root.");
        }

        var result = await Run(path, ct, "remote", "get-url", "origin");
        return result.Require("The checkout needs a Git origin remote.");
    }

    public async Task<string> Branch(string path, CancellationToken ct) =>
        (await Run(path, ct, "branch", "--show-current")).Require("Cannot determine the checkout branch.");

    public bool HasFile(string path, string relative)
    {
        try
        {
            return File.Exists(LocalFiles.Under(path, relative));
        }
        catch (FlowException)
        {
            return false;
        }
    }

    public bool CanRun(string path, string command)
    {
        if (string.IsNullOrWhiteSpace(command) || command.IndexOfAny(['\r', '\n', '|', ';', '&', '>', '<']) >= 0)
        {
            return false;
        }

        var words = command.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var program = words[0];
        if (program.Contains('/') || program.Contains('\\'))
        {
            if (program.StartsWith("./") || program.StartsWith(".\\"))
            {
                program = program[2..];
            }

            if (!RegisterProject.SafeRelative(program) || !HasFile(path, program))
            {
                return false;
            }

            return OperatingSystem.IsWindows()
                ? Path.GetExtension(program).ToLowerInvariant() is ".cmd" or ".bat" or ".exe"
                : (File.GetUnixFileMode(LocalFiles.Under(path, program)) & UnixFileMode.UserExecute) != 0;
        }
        if (Command.Locate(program) is null)
        {
            return false;
        }

        if (words.Length > 1 && !words[1].StartsWith('-') && program is "node" or "python" or "python3" or "bash" or "pwsh")
        {
            return HasFile(path, words[1]);
        }

        return true;
    }

    public async Task<GitProof> Inspect(Workspace project, string folder, Checkpoint checkpoint, CancellationToken ct)
    {
        var path = folder + "/checkpoint.json";
        try
        {
            if (await Origin(project.Home, ct) != project.Map.HomeRemote)
            {
                return new(null, false, "Home remote differs from the project map.");
            }

            var home = project.Home;
            var revision = (await Run(home, ct, "log", "-1", "--format=%H", "HEAD", "--", path)).Output.Trim();
            if (revision.Length is not (40 or 64) || (await Run(home, ct, "diff", "--quiet", "HEAD", "--", path)).Code != 0)
            {
                return new(null, false);
            }

            var fetched = await Run(home, ct, "rev-parse", "--verify", $"refs/remotes/origin/{project.Map.Trunk}^{{commit}}");
            if (fetched.Code != 0)
            {
                return new(revision, false, "Fetch the Home Repo trunk to verify the checkpoint.");
            }

            var trunk = fetched.Output.Trim();
            if ((await Run(home, ct, "merge-base", "--is-ancestor", revision, trunk)).Code != 0)
            {
                return new(revision, false);
            }

            if ((await Run(home, ct, "diff", "--quiet", "HEAD", trunk, "--", path)).Code != 0)
            {
                return new(revision, false, "The fetched trunk has a different checkpoint. Sync the Home Repo.");
            }

            // A pushed JSON receipt alone cannot prove that a second checkout gets its documents.
            // Resolve one immutable tree for all reads, even if a fetch occurs during verification.
            async Task<string> Blob(string name)
            {
                var content = await Run(home, ct, "cat-file", "blob", $"{trunk}:{folder}/{name}");
                if (content.Code != 0 || content.Output.Length > 2_000_000)
                {
                    throw new FlowException($"Cannot verify {name} on the fetched Home Repo trunk.");
                }

                return content.Output;
            }
            var approved = JsonSerializer.Deserialize<Checkpoint>(await Blob("checkpoint.json"), LocalFiles.Json);
            if (approved is null || JsonSerializer.Serialize(approved, LocalFiles.Json) != JsonSerializer.Serialize(checkpoint, LocalFiles.Json))
            {
                return new(revision, false, "The approved record differs from the fetched checkpoint.");
            }

            await Task.WhenAll(checkpoint.Artifacts.Where(a => a.Name != Workflow.StoryDraft).Select(async artifact =>
            {
                if (Digest.Of(await Blob(artifact.Name)) != artifact.Hash)
                {
                    throw new FlowException($"The approved {artifact.Name} is missing or different on the fetched trunk.");
                }
            }));
            if (checkpoint.Cases.Length > 0)
            {
                var cases = JsonSerializer.Deserialize<CaseDraft[]>(await Blob("cases.json"), LocalFiles.Json);
                if (cases is null || checkpoint.Cases.Any(d => !cases.Any(c => c is not null &&
                    c.Key == d.Key && c.Fingerprint == d.Fingerprint)))
                {
                    return new(revision, false, "The fetched trunk does not contain the reviewed case drafts.");
                }
            }
            return new(revision, true);
        }
        catch (FlowException e)
        {
            return new(null, false, e.Message);
        }
        catch (JsonException)
        {
            return new(null, false, "The fetched checkpoint or case drafts could not be verified.");
        }
    }
}
