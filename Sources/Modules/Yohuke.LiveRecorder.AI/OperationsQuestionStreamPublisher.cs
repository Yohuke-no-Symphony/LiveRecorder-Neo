using System.Text;
using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.AI;

internal sealed class OperationsQuestionStreamPublisher(int requestNumber,
    Func<OperationsQuestionDelta, CancellationToken, Task> publish, TimeProvider clock)
{
    private readonly StringBuilder text = new();
    private int sent;
    private long lastPublished = clock.GetTimestamp();

    internal async Task AppendAsync(string delta, CancellationToken cancellationToken)
    {
        text.Append(delta);
        if (sent == 0 || text.Length - sent >= 1024 || clock.GetElapsedTime(lastPublished) >= TimeSpan.FromMilliseconds(100))
        {
            await TryFlushAsync(cancellationToken);
        }
    }

    internal async Task TryFlushAsync(CancellationToken cancellationToken)
    {
        try
        {
            await FlushAsync(cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is HttpRequestException or IOException)
        {
            lastPublished = clock.GetTimestamp();
        }
    }

    internal async Task FlushAsync(CancellationToken cancellationToken)
    {
        while (sent < text.Length)
        {
            var length = Math.Min(OperationsQuestionInput.MAX_DELTA_LENGTH, text.Length - sent);
            if (sent + length < text.Length && char.IsHighSurrogate(text[sent + length - 1]))
            {
                length--;
            }
            await publish(new(requestNumber, sent, text.ToString(sent, length)), cancellationToken);
            sent += length;
        }
        lastPublished = clock.GetTimestamp();
    }
}
