using System.Diagnostics;
using System.Net;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class PlatformCollectionRateHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private const long MAX_RESPONSE_BYTES = 2 * 1024 * 1024;
    private readonly SemaphoreSlim gate = new(1, 1);
    private long? lastRequestAt;
    private double intervalSeconds;
    private DateTime deadlineUtc;

    internal int? RetryAfterSeconds { get; private set; }

    internal void Configure(double interval, DateTime deadline)
    {
        intervalSeconds = interval;
        deadlineUtc = deadline;
        RetryAfterSeconds = null;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var wait = lastRequestAt is { } started
                ? TimeSpan.FromSeconds(intervalSeconds) - Stopwatch.GetElapsedTime(started) : TimeSpan.Zero;
            if (DateTime.UtcNow >= deadlineUtc || wait > TimeSpan.Zero && wait >= deadlineUtc - DateTime.UtcNow - TimeSpan.FromSeconds(1))
            {
                throw new TimeoutException("PlatformRequestIntervalExceedsLease");
            }
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, ct);
            }
            var remaining = deadlineUtc - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException("PlatformRequestIntervalExceedsLease");
            }
            using var network = CancellationTokenSource.CreateLinkedTokenSource(ct);
            network.CancelAfter(remaining < TimeSpan.FromSeconds(20) ? remaining : TimeSpan.FromSeconds(20));
            lastRequestAt = Stopwatch.GetTimestamp();
            var response = await base.SendAsync(request, network.Token);
            try
            {
                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.PreconditionFailed)
                {
                    var retry = response.Headers.RetryAfter;
                    var delay = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow);
                    RetryAfterSeconds = delay is null ? null : (int)Math.Clamp(Math.Ceiling(delay.Value.TotalSeconds), 0, 86400);
                }
                if (response.IsSuccessStatusCode)
                {
                    await response.Content.LoadIntoBufferAsync(MAX_RESPONSE_BYTES, network.Token);
                }
                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            gate.Dispose();
        }
        base.Dispose(disposing);
    }
}
