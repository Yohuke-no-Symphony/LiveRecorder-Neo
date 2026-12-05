using System.Diagnostics;
using System.Net;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class PlatformCollectionRateHandler(HttpMessageHandler? inner = null, PlatformCollectionRequestGate? requestGate = null,
    bool paceInSerial = false) : DelegatingHandler(inner ?? new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
{
    private const long MAX_RESPONSE_BYTES = 2 * 1024 * 1024;
    private readonly SemaphoreSlim gate = new(1, 1);
    private long? lastRequestAt;
    private TimeSpan interval;
    private DateTime deadlineUtc = DateTime.MaxValue;
    private string? permitToken;

    internal void Configure(double intervalSeconds, DateTime deadline, string? parallelLeaseToken)
    {
        if (parallelLeaseToken is not null && (requestGate is null || !double.IsFinite(intervalSeconds) || intervalSeconds <= 0))
        {
            throw new InvalidDataException("The coordinator returned an invalid parallel platform collection lease.");
        }
        interval = TimeSpan.FromSeconds(intervalSeconds);
        deadlineUtc = deadline;
        permitToken = parallelLeaseToken;
    }

    internal static int? RetryAfterSeconds(TimeSpan? value) =>
        value is { } delay ? (int)Math.Clamp(Math.Ceiling(delay.TotalSeconds), 0, int.MaxValue) : null;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (permitToken is { } token)
            {
                await requestGate!.WaitForPermitAsync(token, interval, deadlineUtc, ct);
            }
            else if (paceInSerial)
            {
                await WaitForSerialIntervalAsync(ct);
            }
            var remaining = deadlineUtc == DateTime.MaxValue ? TimeSpan.FromSeconds(20) : deadlineUtc - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException("PlatformRequestIntervalExceedsLease");
            }
            using var network = CancellationTokenSource.CreateLinkedTokenSource(ct);
            network.CancelAfter(remaining < TimeSpan.FromSeconds(20) ? remaining : TimeSpan.FromSeconds(20));
            network.Token.ThrowIfCancellationRequested();
            lastRequestAt = Stopwatch.GetTimestamp();
            if (permitToken is null)
            {
                requestGate?.ObserveSerialRequest();
            }
            var response = await base.SendAsync(request, network.Token);
            try
            {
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

    private async Task WaitForSerialIntervalAsync(CancellationToken ct)
    {
        var wait = lastRequestAt is { } started ? interval - Stopwatch.GetElapsedTime(started) : TimeSpan.Zero;
        if (DateTime.UtcNow >= deadlineUtc || wait > TimeSpan.Zero && wait >= deadlineUtc - DateTime.UtcNow - TimeSpan.FromSeconds(1))
        {
            throw new TimeoutException("PlatformRequestIntervalExceedsLease");
        }
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, ct);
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
