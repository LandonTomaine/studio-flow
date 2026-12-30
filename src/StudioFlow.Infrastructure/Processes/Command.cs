using System.ComponentModel;
using System.Diagnostics;
using StudioFlow.Application.Projects;

namespace StudioFlow.Infrastructure.Processes;

public sealed record CommandResult(int Code, string Output)
{
    public string Require(string message) => Code == 0 ? Output.TrimEnd('\r', '\n') : throw new FlowException(message);
}

public static class Command
{
    public static async Task<CommandResult> Run(string executable, IEnumerable<string> args, string? cwd,
        CancellationToken ct, int seconds = 20, IReadOnlyDictionary<string, string>? environment = null)
    {
        using var process = new Process();
        var info = process.StartInfo;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardError = info.RedirectStandardOutput = info.RedirectStandardInput = true;
        info.FileName = executable == "git" ? Locate("git") ?? throw new FlowException("Install Git on PATH.") : executable;
        info.StandardOutputEncoding = System.Text.Encoding.UTF8;
        if (cwd is not null)
        {
            info.WorkingDirectory = cwd;
        }

        foreach (var argument in args)
        {
            info.ArgumentList.Add(argument);
        }

        if (executable == "git")
        {
            foreach (var key in info.Environment.Keys.ToArray())
            {
                if (key.StartsWith("GIT_TRACE", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("GIT_CONFIG_KEY_", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("GIT_CONFIG_VALUE_", StringComparison.OrdinalIgnoreCase) ||
                    key.ToUpperInvariant() is "GIT_CURL_VERBOSE" or "GIT_ASKPASS" or "GIT_CONFIG_COUNT" or "GIT_CONFIG_PARAMETERS"
                        or "GIT_DIR" or "GIT_WORK_TREE" or "GIT_COMMON_DIR" or "GIT_INDEX_FILE" or "GIT_EXEC_PATH" or "GIT_OBJECT_DIRECTORY")
                {
                    info.Environment.Remove(key);
                }
            }
        }

        if (environment is not null)
        {
            foreach (var (key, value) in environment)
            {
                info.Environment[key] = value;
            }
        }

        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GCM_INTERACTIVE"] = "never";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            process.Start();
            process.StandardInput.Close();
            // Never include token-bearing command output or diagnostics in a UI error.
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            var output = new System.Text.StringBuilder();
            var buffer = new char[8192];
            int read;
            while ((read = await process.StandardOutput.ReadAsync(buffer.AsMemory(), timeout.Token)) > 0)
            {
                // Never interpret truncated status, Git records or test results as complete.
                if (output.Length + read > 16 * 1024 * 1024)
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    throw new FlowException($"{Path.GetFileName(executable)} produced too much output. Reduce verbosity and check the result before retrying.");
                }
                output.Append(buffer, 0, read);
            }
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            return new(process.ExitCode, output.ToString());
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            ct.ThrowIfCancellationRequested();
            throw new FlowException($"{Path.GetFileName(executable)} timed out. Check the local tool and connection.");
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new FlowException($"Cannot start {Path.GetFileName(executable)}. Check its installation and the checkout path.");
        }
    }

    public static string? Locate(string program)
    {
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        string[] extensions = OperatingSystem.IsWindows() ? ["", ".exe", ".cmd", ".bat"] : [""];
        return (from directory in paths
                where Path.IsPathFullyQualified(directory)
                from ext in extensions
                let candidate = Path.Combine(directory, program + ext)
                where File.Exists(candidate)
                select candidate).FirstOrDefault();
    }
}
