using System.Text.Json;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure;

namespace StudioFlow.Web;

// One known workspace file. No public route, browser-supplied conversation ID or network permission.
internal sealed class SetupRequests(Studio studio) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (studio.SetupRequests is not { } requests)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(400));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await requests.Receive(studio.Bootstrap, stoppingToken);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or FlowException)
            {
                // An incomplete, invalid or withdrawn request grants no access. Never log the packet.
            }
        }
    }
}
