using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Infrastructure.Recording;

internal sealed class LocalSessionEventCapture : IAsyncDisposable
{
    private readonly string directory;
    private readonly CancellationTokenSource cancellation;
    private readonly SemaphoreSlim writeGate = new(1);
    private readonly Task capture;
    private readonly TaskCompletionSource firstEvent;
    private SessionEventWriter? writer;

    internal LocalSessionEventCapture(string directory, bool archive, TaskCompletionSource firstEvent,
        Func<LocalSessionEventCapture, CancellationToken, Task> receive, CancellationToken cancellationToken)
    {
        this.directory = Path.Combine(directory, "弹幕");
        this.firstEvent = firstEvent;
        writer = archive ? new(this.directory) : null;
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        capture = receive(this, cancellation.Token);
    }

    internal bool IsCompleted => capture.IsCompleted;

    internal async Task ConfigureAsync(bool archive, CancellationToken ct)
    {
        await writeGate.WaitAsync(ct);
        try
        {
            if (archive && writer is null)
            {
                writer = new(directory);
            }
            else if (!archive && writer is { } previous)
            {
                writer = null;
                await previous.DisposeAsync();
            }
        }
        finally
        {
            writeGate.Release();
        }
    }

    internal async Task WriteAsync(RecordedEventEnvelope item, CancellationToken ct)
    {
        await writeGate.WaitAsync(ct);
        try
        {
            if (writer is not null)
            {
                await writer.WriteAsync(item, ct);
                if (item.Kind != "Gap")
                {
                    firstEvent.TrySetResult();
                }
            }
        }
        finally
        {
            writeGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await cancellation.CancelAsync();
            await capture;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            try
            {
                await ConfigureAsync(false, CancellationToken.None);
            }
            finally
            {
                cancellation.Dispose();
                writeGate.Dispose();
            }
        }
    }
}
