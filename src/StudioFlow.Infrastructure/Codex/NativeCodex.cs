using System.ComponentModel;
using System.Diagnostics;
using StudioFlow.Application.Delivery;
using StudioFlow.Application.Projects;

namespace StudioFlow.Infrastructure.Codex;

public sealed class NativeCodex : INativeCodex
{
    // The browser follows this link only on a user click. Never substitute the current folder.
    public static string? DraftLink(string? folder, string prompt) =>
        folder is not null && Path.IsPathFullyQualified(folder) && Directory.Exists(folder) && !string.IsNullOrWhiteSpace(prompt)
            ? $"codex://new?path={Uri.EscapeDataString(folder)}&prompt={Uri.EscapeDataString(prompt)}"
            : null;

    public void Open(Guid thread)
    {
        if (thread == Guid.Empty)
        {
            throw new FlowException("No original conversation is registered.");
        }

        if (!TryLaunch($"codex://threads/{thread:D}"))
        {
            throw new FlowException("The native Codex link could not open. Check the desktop app and copy the original thread ID.");
        }
    }

    internal static bool TryLaunch(string link)
    {
        try
        {
            using var opened = Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
