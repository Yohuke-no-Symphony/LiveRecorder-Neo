using System.Diagnostics;
using Yohuke.LiveRecorder.Analytics.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class AudienceMedalSampling(AudienceMedalWorkerTransport transport, AudienceMedalWallReader wall)
{
    internal async Task<TimeSpan?> RunOnceAsync(CancellationToken stopping)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var lease = await transport.ClaimAsync(timeout.Token);
        if (lease is null)
        {
            return null;
        }
        var remaining = lease.LeaseUntilUtc - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            return null;
        }
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(remaining.TotalSeconds, 120)));
        var credentials = await transport.CredentialsAsync(lease, timeout.Token);
        var started = Stopwatch.GetTimestamp();
        timeout.Token.ThrowIfCancellationRequested();
        var result = await wall.ReadAsync(lease, credentials, timeout.Token);
        await transport.CompleteAsync(lease, result, timeout.Token);
        if (lease.RequiresRequestPermit)
        {
            return TimeSpan.Zero;
        }
        if (credentials.RequestIntervalSeconds is not > 0 || result.Status is "RateLimited" or "AccountUnavailable")
        {
            return null;
        }
        var delay = TimeSpan.FromSeconds(credentials.RequestIntervalSeconds.Value) - Stopwatch.GetElapsedTime(started);
        return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
    }
}
