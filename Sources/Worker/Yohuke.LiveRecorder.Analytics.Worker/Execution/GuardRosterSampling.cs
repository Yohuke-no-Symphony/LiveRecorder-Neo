using System.Diagnostics;
using Yohuke.LiveRecorder.Analytics.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class GuardRosterSampling(GuardRosterWorkerTransport transport, GuardRosterReader reader, Action<string>? log = null)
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
        var started = Stopwatch.GetTimestamp();
        var result = await reader.ReadAsync(lease, timeout.Token);
        await transport.CompleteAsync(lease, result, timeout.Token);
        if (result.Status != "Complete")
        {
            log?.Invoke("Guard roster page could not be collected (" + result.Status + ":" + (result.Error ?? "PlatformCooldown") + ").");
            return lease.RequiresRequestPermit ? TimeSpan.Zero : null;
        }
        if (lease.RequiresRequestPermit)
        {
            return TimeSpan.Zero;
        }
        var delay = TimeSpan.FromSeconds(lease.RequestIntervalSeconds) - Stopwatch.GetElapsedTime(started);
        return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
    }
}
