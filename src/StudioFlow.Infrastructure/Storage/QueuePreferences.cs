using StudioFlow.Application.Delivery;

namespace StudioFlow.Infrastructure.Storage;

public sealed class QueuePreferences(LocalFiles files) : IQueuePreferences
{
    private string FilePath => files.PathFor("queue-defaults.json");
    public QueueSettings Read() => LocalFiles.Optional<QueueSettings>(FilePath) ?? new();
    public void Save(QueueSettings value) => LocalFiles.Write(FilePath, value);
}
