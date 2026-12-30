using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using StudioFlow.Application.Features;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Web;

// Both Windows entry points wait for the same local installation on a second click.
[SupportedOSPlatform("windows")]
internal static class Desktop
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string title, uint type);

    private static EventWaitHandle? Instance(string name, bool reopenOnly, out bool first)
    {
        if (!reopenOnly)
        {
            return new EventWaitHandle(false, EventResetMode.ManualReset, name, out first);
        }

        first = false;
        return EventWaitHandle.TryOpenExisting(name, out var ready) ? ready : null;
    }

    public static async Task<int> Run(bool background, bool source = false, bool reopenOnly = false)
    {
        var root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var port = LocalWeb.Port;
        var url = $"http://127.0.0.1:{port}/";
        void Tell(string message)
        {
            if (background)
            {
                Console.Error.WriteLine(message);
            }
            else
            {
                _ = MessageBox(IntPtr.Zero, message, "Studio Flow", 0x30);
            }
        }

        try
        {
            // In a source build, bin/Release/net11.0 sits three levels below the Web content root.
            Directory.SetCurrentDirectory(source ? Path.GetFullPath("../../..", root) : root);
            var complete = source ? File.Exists("StudioFlow.Web.csproj") :
                File.Exists("helpers/StudioFlow.Cli.dll") && File.Exists("helpers/StudioFlow.Runner.dll") &&
                File.Exists("runtime/dotnet.exe") && File.Exists(".agents/plugins/marketplace.json") &&
                File.Exists("plugins/studio-flow/.codex-plugin/plugin.json");
            if (!complete || !File.Exists("wwwroot/mark.svg"))
            {
                Tell(source ? "Extract the full repo and reopen Start Studio Flow.cmd." :
                    "Extract the whole Studio Flow ZIP to a folder, then open Studio Flow.exe there.");
                return 2;
            }
            var files = new LocalFiles();
            var name = Digest.Of(root.ToUpperInvariant(), files.Root.ToUpperInvariant(), url);
            using var ready = Instance(@"Local\StudioFlow-" + name, reopenOnly, out var first);
            if (ready is null)
            {
                return 3; // No matching source host. The launcher must build before starting.
            }

            if (!first && !ready.WaitOne(TimeSpan.FromSeconds(15)))
            {
                Tell("Studio Flow is still starting. Wait a moment and open it again.");
                return 2;
            }

            // Give a short correction before Kestrel writes a startup trace. The bind below remains authoritative.
            if (source && first && IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Any(e => e.Port == port && (e.Address.Equals(IPAddress.Loopback) || e.Address.Equals(IPAddress.Any))))
            {
                Tell($"Another app is using port {port}. Reopen Studio Flow when the port is free.");
                return 2;
            }
            await using var web = first ? LocalWeb.Build([]) : null;
            if (web is not null)
            {
                await web.StartAsync();
            }

            using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(5) };
            var page = await http.GetStringAsync(url);
            if (!page.Contains("Local projects · Studio Flow", StringComparison.Ordinal))
            {
                throw new IOException("Unexpected response.");
            }

            if (first)
            {
                ready.Set();
            }

            if (background)
            {
                Console.WriteLine($"Studio Flow {(first ? "ready" : "already open")} · {url}");
            }
            else
            {
                if (source && first)
                {
                    Console.WriteLine($"Studio Flow is running at {url} Keep this window open while you use it.");
                }

                try
                {
                    using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    Tell($"Studio Flow is running. Open {url} in your browser.");
                }
            }
            if (web is not null)
            {
                await web.WaitForShutdownAsync();
            }

            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
            ArgumentException or InvalidOperationException or OperationCanceledException or NetworkInformationException or System.Net.Sockets.SocketException)
        {
            Tell($"Studio Flow couldn’t start on this computer. Check that port {port} is free and the app can read its files, then reopen it.");
            return 2;
        }
    }
}
