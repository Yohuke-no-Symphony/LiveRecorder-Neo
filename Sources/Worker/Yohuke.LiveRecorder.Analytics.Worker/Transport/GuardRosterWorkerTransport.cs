using System.Net;
using System.Net.Http.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Transport;

internal sealed class GuardRosterWorkerTransport(WorkerConnectionOptions options, HttpMessageHandler? handler = null) : IDisposable
{
    private readonly WorkerTransferClient client = new(options, "api/worker/analytics/guards", handler: handler);

    internal async Task<GuardRosterAssignment?> ClaimAsync(CancellationToken ct)
    {
        using var request = client.CreateWorkerRequest(HttpMethod.Post, "claim");
        using var response = await client.SendHeadersAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }
        await client.RequireSuccessAsync(request, response, ct);
        return await response.Content.ReadFromJsonAsync<GuardRosterAssignment>(WorkerProtocol.JsonOptions, ct)
            ?? throw new InvalidDataException("The coordinator returned an empty guard roster assignment.");
    }

    internal async Task CompleteAsync(GuardRosterAssignment lease, GuardRosterPage result, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var request = client.CreateWorkerRequest(HttpMethod.Post, Uri.EscapeDataString(lease.SnapshotId) + "/complete");
                request.Headers.Add("X-Guard-Lease-Token", lease.LeaseToken);
                request.Content = JsonContent.Create(result, options: WorkerProtocol.JsonOptions);
                using var response = await client.SendHeadersAsync(request, ct);
                await client.RequireSuccessAsync(request, response, ct);
                return;
            }
            catch (Exception error) when (attempt < 2 && !ct.IsCancellationRequested && WorkerTransferClient.CanRetry(error))
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt + 1), ct);
            }
        }
    }

    public void Dispose() => client.Dispose();
}
