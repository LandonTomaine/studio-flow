using System.Globalization;

namespace StudioFlow.Application.Projects;

// A single choice per target. Comma-separated Azure Pipelines definition IDs
// keep the portable map and value comparison simple.
public sealed record DeliveryPlan(string? Builds = null, string? Full = null)
{
    public string Summary => Builds is null ? $"Local · {Full}" : $"PR builds · {Builds}";

    public int[] Definitions()
    {
        if (Builds is null && !string.IsNullOrWhiteSpace(Full))
        {
            return [];
        }

        if (Full is null && !string.IsNullOrWhiteSpace(Builds))
        {
            var ids = Builds.Split(',', StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).ToArray();
            if (ids.Length is > 0 and <= 16 && ids.All(i => i > 0) && ids.Distinct().Count() == ids.Length)
            {
                return ids;
            }
        }
        throw new FlowException("Choose PR build definition IDs or one full local test command for a repo without PR CI.");
    }

    // Native Codex runs these as individual commands. No shell interpolation,
    // chained commands, inline code or executable selected from test output.
    public static bool Plain(string command)
    {
        if (command.Length is 0 or > 512 || !command.All(c => char.IsAsciiLetterOrDigit(c) || " -_./:+=,@".Contains(c)))
        {
            return false;
        }

        string[] words = command.Split(' ');
        if (words.Any(w => w.Length == 0 || w.StartsWith('/') || w.StartsWith('@') || w == ".." || w.Contains("../") ||
            w.Contains(":/") || w.ToLowerInvariant() is "-e" or "-command" or "-encodedcommand" or "--eval" or "--print"))
        {
            return false;
        }

        string program = words[0].Split('/')[^1].ToLowerInvariant();
        if (program.EndsWith(".exe", StringComparison.Ordinal))
        {
            program = program[..^4];
        }

        if (program is "echo" or "printf" or "true" or "type" or "cat" or "write-output" or "cmd" or "get-content" ||
            program != "dotnet" && words.Any(w => w.Equals("-c", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return program is not ("pwsh" or "powershell") ||
            words.Length > 2 && words[1].Equals("-File", StringComparison.OrdinalIgnoreCase) && words[2].EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
    }
}
