using System.Diagnostics;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class PlatformCollectionSampling(PlatformCollectionTransport transport, PlatformCollectionReader reader,
    Action<PlatformCollectionAssignment, string>? log = null)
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
        timeout.CancelAfter(remaining);
        var credentials = lease.Kind is PlatformCollectionAssignment.VIDEO_DIRECTORY or PlatformCollectionAssignment.VIDEO_COMMENTS or PlatformCollectionAssignment.VIDEO_REPLIES
            ? await transport.CredentialsAsync(lease, timeout.Token) : null;
        if (credentials?.RequestIntervalSeconds is { } currentInterval)
        {
            lease = lease with { RequestIntervalSeconds = Math.Max(lease.RequestIntervalSeconds, currentInterval) };
        }
        void Log(string message) => log?.Invoke(lease, message);

        var started = Stopwatch.GetTimestamp();
        var result = await reader.ReadAsync(lease, credentials, timeout.Token, Log);
        await transport.CompleteAsync(lease, result, timeout.Token);
        if (result.Status != "Complete")
        {
            Log("Platform collection could not complete (" + lease.Kind + ":" + result.Status + ":" + result.Error + ").");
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
