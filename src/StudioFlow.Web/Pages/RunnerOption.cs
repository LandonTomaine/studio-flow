using StudioFlow.Infrastructure;
using StudioFlow.Infrastructure.Storage;

namespace StudioFlow.Web.Pages;

internal static class RunnerOption
{
    internal const string Disabled = "Enable runner and queueing in Project settings.";
    internal static bool Enabled(Studio studio) =>
        LocalFiles.Optional<RunnerVisibility>(studio.Files.PathFor("runner-visibility.json"))?.Enabled == true;

    internal static bool CanQueue(Studio studio) =>
        Enabled(studio) && studio.Runner.Status().Mode is StudioFlow.Application.Delivery.RunnerMode.Running
            or StudioFlow.Application.Delivery.RunnerMode.Paused;

    internal const string StartFirst = "Start the runner before queueing a story.";

    internal static void Save(Studio studio, bool enabled) =>
        LocalFiles.Write(studio.Files.PathFor("runner-visibility.json"), new RunnerVisibility(enabled));

    internal sealed record RunnerVisibility(bool Enabled);
}
