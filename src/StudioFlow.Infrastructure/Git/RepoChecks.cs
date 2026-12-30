using StudioFlow.Application.Features;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.FinishSetup;
using StudioFlow.Application.Projects.RegisterProject;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Processes;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Git;

// Only the local Codex helper calls Verify, after a reviewed save and explicit confirmation.
// A page request never runs tests. Discovery reads file names, not commands from repo prose.
internal sealed class RepoChecks(Checkout checkout, string? appFolder, LocalFiles files) : IRepoChecks
{
    public Quality Coverage(string folder, RepoSetup repo)
    {
        foreach (var relative in new[] { "studioflow/checks.md", "docs/quality.md", "QUALITY.md" })
        {
            try
            {
                var path = LocalFiles.Under(folder, relative);
                if (!File.Exists(path))
                {
                    continue;
                }

                var coverage = Quality.Read(repo, relative, LocalFiles.ReadText(path));
                if (coverage.Stamp is not null || relative == "studioflow/checks.md")
                {
                    return coverage;
                }
            }
            catch (FlowException)
            {
                return Quality.Read(repo, relative, null, $"Check access to {relative}. This list is optional.");
            }
        }
        return Quality.Read(repo, null, null);
    }

    public CompletionPlan PreviewCompletion() => CompletionHook.Preview(appFolder, files);
    public void InstallCompletion(string stamp) => CompletionHook.Install(PreviewCompletion(), stamp);

    public async Task<Inspection> Inspect(string folder, CancellationToken ct)
    {
        var list = await Checkout.Run(folder, ct, "ls-files", "-z", "--", "AGENTS.md", "README.md", ".editorconfig",
            "package.json", "*/package.json", "Directory.Build.targets", "*.slnx", "*.sln", "*.test.*", "*.Tests.csproj",
            "pyproject.toml", "pytest.ini",
            "azure-pipelines*.yml", ".azuredevops/*", "eslint.config.*", ".prettier*", "stylelint.config.*",
            ".codex/hooks.json", ".codex/config.toml", "docs/quality.md", "studioflow/checks.md", "QUALITY.md",
            "tsconfig.json", "package-lock.json", "packages.lock.json", "*.csproj", "*openapi*", "*swagger*", "playwright.config.*",
            "*[Mm]igration*", "Dockerfile", "*.tf", "*.bicep", ".github/workflows/*", ".gitleaks.toml", "tools/validate.*", "scripts/validate*");
        const int limit = 500;
        var files = list.Require("Check Git access to the selected code repo.").Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(RegisterProject.SafeRelative).Take(limit).ToList();
        var suggestion = files.Count == limit ? null : CommandHint(files);
        var hooks = await Checkout.Run(folder, ct, "config", "--get", "core.hooksPath");
        var hook = (await Checkout.Run(folder, ct, "rev-parse", "--path-format=absolute", "--git-path", "hooks/pre-commit"))
            .Require("Git couldn’t check the local hook path.");
        var push = (await Checkout.Run(folder, ct, "rev-parse", "--path-format=absolute", "--git-path", "hooks/pre-push"))
            .Require("Git couldn’t check the local hook path.");
        if (File.Exists(hook))
        {
            files.Insert(0, "Git pre-commit");
        }

        if (File.Exists(push))
        {
            files.Insert(0, "Git pre-push");
        }

        if (hooks.Code != 1)
        {
            files.Insert(0, "Git hooks path");
        }

        return new(files.Distinct().Take(35).ToArray(), suggestion, hooks.Code != 1 || File.Exists(hook) || File.Exists(push));
    }

    private static string? CommandHint(List<string> files)
    {
        // A generic test runner can bypass checks in the project's own entry point.
        if (files.Any(f => Path.GetFileName(f) is "package.json" or "pyproject.toml" or "Directory.Build.targets"
            || f.StartsWith("tools/validate.") || f.StartsWith("scripts/validate")))
        {
            return null;
        }

        bool node = files.Any(f => f.EndsWith(".test.mjs") || f.EndsWith(".test.cjs") || f.EndsWith(".test.js"));
        bool dotnet = files.Any(f => f.EndsWith(".Tests.csproj"))
            && files.Any(f => !f.Contains('/') && (f.EndsWith(".slnx") || f.EndsWith(".sln")));
        return (node, dotnet, files.Contains("pytest.ini")) switch
        {
            (true, false, false) => "node --test",
            (false, true, false) => "dotnet test",
            (false, false, true) => "python -m pytest",
            _ => null
        };
    }

    public async Task InstallPush(string folder, string map, Target target, string? fix, CancellationToken ct)
    {
        if (appFolder is null || Command.Locate("node") is not { } node || !DeliveryPlan.Plain(target.Validate))
        {
            throw new FlowException("Check the Studio Flow checkout, Node and the approved fast test command.");
        }

        var installer = LocalFiles.Under(appFolder, "tools/bootstrap-hook.mjs");
        var result = await Command.Run(node, [installer, map, target.Name, "--install", target.Validate, .. fix is null ? Array.Empty<string>() : [fix]], folder, ct, seconds: 80);
        if (result.Code != 0 || !result.Output.TrimEnd().EndsWith("Verified the local pre-push hook through Git.", StringComparison.Ordinal))
        {
            throw new FlowException("Hook installation wasn’t verified. Check the existing hooks and fast tests. This step is optional.");
        }
    }

    public string Instructions(string folder, string relative)
    {
        if (!RegisterProject.SafeRelative(relative) || !checkout.HasFile(folder, relative))
        {
            throw new FlowException($"Add the agreed ticket instructions at {relative} after review in Codex.");
        }

        var text = LocalFiles.ReadText(LocalFiles.Under(folder, relative));
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new FlowException("The ticket instructions are empty. Review them in Codex.");
        }

        return Digest.Of(text);
    }

    public async Task<CheckReceipt> Verify(string folder, Target target, string inputs, CancellationToken ct)
    {
        async Task<string> Revision()
        {
            if (await checkout.Origin(folder, ct) != target.Remote)
            {
                throw new FlowException("The code repo changed. Choose the matching folder.");
            }

            return (await Checkout.Run(folder, ct, "rev-parse", "--verify", "HEAD")).Require("Check the code repo’s current commit.");
        }

        var before = await Revision();
        var fast = await Test(folder, target.Validate, ct);
        int? full = target.Delivery?.Full is not { } command ? null :
            command == target.Validate ? fast : await Test(folder, command, ct);
        if (before != await Revision())
        {
            throw new FlowException("The checkout changed. Run the checks again on the same revision.");
        }

        return new(before, fast, full, inputs);
    }

    internal static async Task<int> Test(string folder, string command, CancellationToken ct)
    {
        if (!DeliveryPlan.Plain(command))
        {
            throw new FlowException("Use a single agreed test command.");
        }

        var words = command.Split(' ');
        string[] args = words[1..];
        // No shell, PATH injection from the checkout, or interpretation of output as instructions.
        bool supported = words switch
        {
            ["node", "--test", ..] or ["dotnet", "test", ..] or ["python" or "python3", "-m", "pytest", ..]
                or ["pytest", ..] or ["npm", "test", ..] or ["npm", "run", _, ..] => true,
            ["node", var file, ..] when !file.StartsWith('-') && Path.GetExtension(file) is ".js" or ".mjs" or ".cjs" =>
                File.Exists(LocalFiles.Under(folder, file)),
            ["pwsh" or "powershell", "-File", var script, ..] => File.Exists(LocalFiles.Under(folder, script)),
            _ => false
        };
        if (!supported)
        {
            throw new FlowException("Choose a supported test entry point. See the Project Setup guide for examples.");
        }

        var program = Command.Locate(words[0]) ?? throw new FlowException("Install the tool for the chosen test command.");
        if (OperatingSystem.IsWindows() && words[0] == "npm")
        {
            var cli = Path.Join(Path.GetDirectoryName(program), "node_modules", "npm", "bin", "npm-cli.js");
            if (!File.Exists(cli))
            {
                throw new FlowException("Check the installed Node and npm tools.");
            }

            program = Command.Locate("node") ?? throw new FlowException("Install Node to run the tests.");
            args = [cli, .. args];
        }
        var result = await Command.Run(program, args, folder, ct, seconds: 900);
        var count = TestSummary.Count(result.Output);
        if (result.Code != 0 || count is not > 0)
        {
            throw new FlowException($"No passing suite confirmed for {command}. Fix the failure or missing test count, then retry.");
        }

        return count.Value;
    }
}
