using Yohuke.LiveRecorder.Analytics.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class PlatformCollectionRequestGate(PlatformCollectionPermitTransport permits, TimeProvider time)
{
    private long? lastRequestAt;
    private TimeSpan lastParallelInterval;

    internal Task WaitUntilNextClaimAsync(CancellationToken ct) => Task.Delay(Delay(lastParallelInterval), time, ct);

    internal async Task WaitForPermitAsync(string token, TimeSpan interval, DateTime deadlineUtc, CancellationToken ct)
    {
        var delay = Delay(interval);
        if (delay >= deadlineUtc - time.GetUtcNow().UtcDateTime)
        {
            throw new TimeoutException("PlatformRequestIntervalExceedsLease");
        }
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, time, ct);
        }
        await permits.AuthorizeAsync(token, ct);
        lastRequestAt = time.GetTimestamp();
        lastParallelInterval = interval;
    }

    internal void ObserveSerialRequest()
    {
        lastRequestAt = time.GetTimestamp();
        lastParallelInterval = TimeSpan.Zero;
    }

    private TimeSpan Delay(TimeSpan interval)
    {
        var remaining = lastRequestAt is { } started ? interval - time.GetElapsedTime(started) : TimeSpan.Zero;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }
}
