using Yohuke.LiveRecorder.Analytics.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class AudienceMedalSampling(AudienceMedalWorkerTransport transport, AudienceMedalWallReader wall)
{
    internal async Task RunOnceAsync(CancellationToken stopping)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var lease = await transport.ClaimAsync(timeout.Token);
        if (lease is null)
        {
            return;
        }
        var remaining = lease.LeaseUntilUtc - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            return;
        }
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(remaining.TotalSeconds, 120)));
        var credentials = await transport.CredentialsAsync(lease, timeout.Token);
        timeout.Token.ThrowIfCancellationRequested();
        var result = await wall.ReadAsync(lease.Uid, credentials, timeout.Token);
        await transport.CompleteAsync(lease, result, timeout.Token);
    }
}
