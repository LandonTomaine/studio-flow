using System.ComponentModel;
using System.Diagnostics;
using StudioFlow.Application.Delivery.ControlRunner;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure.Codex;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Processes;

// Only the sibling build from the checkout running the site. No request-supplied
// executable, arguments, path, port or working directory.
internal sealed class LocalRunnerStart(LocalFiles files) : IRunnerStart
{
    public void Start(Guid reservation)
    {
        if (BootstrapChat.FindCheckout() is not { } root || BootstrapChat.Helper(root, runner: true) is not { } dll)
        {
            throw Missing();
        }

        var dotnet = BootstrapChat.Host(root);
        if (!File.Exists(dotnet) || !File.Exists(dll))
        {
            throw Missing();
        }

        var start = new ProcessStartInfo(dotnet)
        {
            WorkingDirectory = Path.GetDirectoryName(dll)!,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            ArgumentList = { dll, "--start", reservation.ToString("D") }
        };
        start.Environment["STUDIOFLOW_DATA"] = files.Root;
        try
        {
            using var child = Process.Start(start);
            if (child is null)
            {
                throw Missing();
            }
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            throw new FlowException("Couldn’t start the runner. Check access to this Studio Flow build and try again.");
        }
    }

    private static FlowException Missing() => new("Check that you extracted the full Studio Flow folder or built the runner. Then start it here.");
}
