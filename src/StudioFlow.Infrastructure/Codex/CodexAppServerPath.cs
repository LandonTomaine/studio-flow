using System.ComponentModel;
using System.Diagnostics;
using StudioFlow.Infrastructure.Processes;

namespace StudioFlow.Infrastructure.Codex;

internal static class CodexAppServerPath
{
    public static string? Locate() =>
        (OperatingSystem.IsWindows() ? Desktop.Value : null) ??
        Command.Locate(OperatingSystem.IsWindows() ? "codex.exe" : "codex");

    private static readonly Lazy<string?> Desktop = new(FindWindowsDesktop);

    private static string? FindWindowsDesktop()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
        var shell = Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(shell))
        {
            return null;
        }

        var start = new ProcessStartInfo(shell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        };
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
            "(Get-AppxPackage -Name OpenAI.Codex | Sort-Object Version -Descending | Select-Object -First 1).InstallLocation" })
        {
            start.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(8000))
            {
                process.Kill();
                return null;
            }
            var folder = output.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0 || !Path.IsPathFullyQualified(folder) ||
                !string.Equals(Path.GetDirectoryName(folder), packages, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(folder).StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var exe = Path.Combine(folder, "app", "resources", "codex.exe");
            return File.Exists(exe) ? exe : null;
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
