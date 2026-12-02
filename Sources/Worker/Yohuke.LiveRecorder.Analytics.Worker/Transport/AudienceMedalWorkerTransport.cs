using System.Net;
using System.Net.Http.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Transport;

internal sealed class AudienceMedalWorkerTransport(WorkerConnectionOptions options, HttpMessageHandler? handler = null) : IDisposable
{
    private const string LEASE_HEADER = "X-Medal-Lease-Token";
    private readonly WorkerTransferClient client = new(options, "api/worker/analytics/medals", handler: handler);

    internal async Task<AudienceMedalAssignment?> ClaimAsync(CancellationToken ct)
    {
        using var request = client.CreateWorkerRequest(HttpMethod.Post, "claim");
        using var response = await client.SendHeadersAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }
        await client.RequireSuccessAsync(request, response, ct);
        return await response.Content.ReadFromJsonAsync<AudienceMedalAssignment>(WorkerProtocol.JsonOptions, ct)
            ?? throw new InvalidDataException("The coordinator returned an empty medal assignment.");
    }

    internal async Task<AudienceMedalCredentials> CredentialsAsync(AudienceMedalAssignment lease, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, lease, "credentials");
        using var response = await client.SendHeadersAsync(request, ct);
        await client.RequireSuccessAsync(request, response, ct);
        return await response.Content.ReadFromJsonAsync<AudienceMedalCredentials>(WorkerProtocol.JsonOptions, ct)
            ?? throw new InvalidDataException("The coordinator returned empty medal credentials.");
    }

    internal async Task CompleteAsync(AudienceMedalAssignment lease, AudienceMedalWorkerResult result, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var request = Request(HttpMethod.Post, lease, "complete");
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

    private HttpRequestMessage Request(HttpMethod method, AudienceMedalAssignment lease, string endpoint)
    {
        var request = client.CreateWorkerRequest(method, Uri.EscapeDataString(lease.JobId) + "/" + endpoint);
        request.Headers.Add(LEASE_HEADER, lease.LeaseToken);
        return request;
    }

    public void Dispose() => client.Dispose();
}
