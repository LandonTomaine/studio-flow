using System.Runtime.InteropServices;
using StudioFlow.Application.Projects.RegisterProject;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Infrastructure.Codex;

// Discover a known source build or the fixed Windows archive, never a browser-supplied location.
internal static class BootstrapChat
{
    internal static string? FindCheckout()
    {
        var bin = new DirectoryInfo(AppContext.BaseDirectory);
        var root = bin.Name == "helpers" ? bin.Parent : bin;
        if (root is not null && Packaged(root.FullName))
        {
            return root.FullName;
        }

        for (var dir = bin; dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Join(dir.FullName, "StudioFlow.slnx")) &&
                File.Exists(Path.Join(dir.FullName, "src", "StudioFlow.Web", "StudioFlow.Web.csproj")))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    internal static bool Packaged(string root) => OperatingSystem.IsWindows() &&
        File.Exists(Path.Join(root, "Studio Flow.exe")) && File.Exists(Path.Join(root, "StudioFlow.Web.dll"));

    internal static string Host(string root)
    {
        if (Packaged(root))
        {
            return LocalFiles.Under(root, "runtime/dotnet.exe");
        }

        var runtime = RuntimeEnvironment.GetRuntimeDirectory();
        return Path.GetFullPath(Path.Join(runtime, "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
    }

    internal static string? Helper(string root, bool runner = false)
    {
        var name = runner ? "StudioFlow.Runner" : "StudioFlow.Cli";
        if (Packaged(root))
        {
            return LocalFiles.Under(root, $"helpers/{name}.dll");
        }

        var build = new DirectoryInfo(AppContext.BaseDirectory);
        var output = $"{build.Parent?.Name}/{build.Name}";
        return build.Parent?.Parent?.Name == "bin" && RegisterProject.SafeRelative(output)
            ? LocalFiles.Under(root, $"src/{name}/bin/{output}/{name}.dll") : null;
    }
}
