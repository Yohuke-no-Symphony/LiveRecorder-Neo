using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Recording.Worker.Storage;

namespace Yohuke.LiveRecorder.Recording.Worker.Capture;

internal sealed class RecordingEventArchiveSink(RecordingSpool spool) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private RecordingSpoolSession? capture;
    private SessionEventWriter? writer;

    internal async Task SwitchAsync(RecordingSpoolSession? next, bool enabled, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (capture?.DirectoryPath == next?.DirectoryPath && (writer is not null) == enabled)
            {
                return;
            }
            if (writer is not null)
            {
                await writer.DisposeAsync();
                writer = null;
            }
            capture = next;
            if (enabled && next is not null)
            {
                spool.UpdateSession(next.DirectoryPath, value => value.Descriptor = value.Descriptor with { HasDanmu = true });
                writer = new(Path.Combine(next.DirectoryPath, "弹幕"), commit => spool.RecordEventsAsync(next.DirectoryPath, commit));
            }
        }
        finally
        {
            gate.Release();
        }
    }

    internal async Task WriteAsync(RecordedEventEnvelope item, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (writer is null || capture is null)
            {
                return;
            }
            var descriptor = capture.State.Descriptor;
            var origin = descriptor.EventOffsetOriginUtc ?? descriptor.StartedAtUtc;
            item.OffsetMs = Math.Max(0, ((item.SourceTimeUtc ?? item.ReceivedAtUtc) - origin).TotalMilliseconds);
            await writer.WriteAsync(item, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await SwitchAsync(null, false, CancellationToken.None);
        gate.Dispose();
    }
}
