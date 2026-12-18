using System.Text.Json;
using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.FinishSetup;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Codex;

// One reviewed, project-local hook definition in the Studio Flow workspace where interactive tickets start.
// No global settings or native trust changes. A second profile cannot replace the first one's binding.
public static partial class CompletionHook
{
    internal static CompletionPlan Preview(string? app, LocalFiles files)
    {
        if (app is null || !File.Exists(BootstrapChat.Host(app)))
        {
            throw new FlowException("Open the Studio Flow checkout and check .NET before reviewing the optional hook.");
        }

        var dotnet = BootstrapChat.Host(app);
        var cli = BootstrapChat.Packaged(app) ? BootstrapChat.Helper(app)! :
            LocalFiles.Under(app, "src/StudioFlow.Cli/bin/Release/net11.0/StudioFlow.Cli.dll");
        if (!File.Exists(cli))
        {
            throw new FlowException("Build the Release helper before reviewing the optional hook.");
        }

        var path = LocalFiles.Under(app, ".codex/hooks.json");
        // Only literal paths. Reject expansions or special shell characters.
        static string Quote(string value) =>
            value.All(c => char.IsLetterOrDigit(c) || " _-.:/\\".Contains(c))
                ? "\"" + value + "\"" : throw new FlowException("This folder can’t safely be used in a hook command.");
        string host = Quote(dotnet);
        if (OperatingSystem.IsWindows())
        {
            host = dotnet.Contains(' ') ? "& " + host : dotnet;
        }

        var command = $"{host} {Quote(cli)} completion-hook {Quote(files.Root)}";
        var handlers = new[] { new { hooks = new[] { new { type = "command", command, timeout = 15 } } } };
        var contents = JsonSerializer.Serialize(new { hooks = new { UserPromptSubmit = handlers, Stop = handlers } }) + "\n";
        var exists = File.Exists(path);
        if (File.Exists(LocalFiles.Under(app, ".codex/config.toml")) || exists && LocalFiles.ReadText(path) != contents)
        {
            throw new FlowException("Keep the existing Codex settings. Check for an equivalent completion hook in Codex before making changes.");
        }

        return new(path, contents, Digest.Of(path, contents), exists);
    }

    internal static void Install(CompletionPlan plan, string reviewed)
    {
        if (plan.Stamp != reviewed)
        {
            throw new FlowException("The Codex hook changed. Review it again.");
        }

        if (plan.Exists)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(plan.File)!);
            using var file = new FileStream(plan.File, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(file);
            writer.Write(plan.Contents);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new FlowException("Couldn’t create a new local hook. Check existing files and permissions in Codex.");
        }
    }
}
