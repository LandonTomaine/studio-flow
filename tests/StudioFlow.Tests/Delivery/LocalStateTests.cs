using StudioFlow.Application.Delivery;
using StudioFlow.Infrastructure.Storage;
using StudioFlow.Tests.Fixtures;

namespace StudioFlow.Tests.Delivery;

public sealed class LocalStateTests
{
    [Fact]
    public async Task RunState_ShouldSaveAtomically_WhenWindowsReaderBrieflyHoldsTheFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new RunnerFixture();
        var run = await fixture.Add();
        var path = Path.Join(fixture.Folder, "runs", $"{run.Id:N}.json");
        var pending = path + ".replacement";
        LocalFiles.Write(pending, run with { Message = "Current progress" });

        using var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var retries = 0;
        LocalFiles.ReplaceWithRetry(pending, path, overwrite: true, () =>
        {
            Assert.Equal(1, ++retries);
            Assert.Null(LocalFiles.Read<Run>(path).Message);
            reader.Dispose();
        });

        Assert.Equal(1, retries);
        Assert.Equal("Current progress", fixture.Runs.Get(run.Id).Message);
        Assert.False(File.Exists(pending));
    }
}
