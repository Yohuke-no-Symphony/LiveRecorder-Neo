using System.Net;
using System.Net.Http.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Transport;

internal sealed class PlatformCollectionTransport(WorkerConnectionOptions options, HttpMessageHandler? handler = null) : IDisposable
{
    private readonly WorkerTransferClient client = new(options, "api/worker/analytics/platform", handler: handler);

    internal async Task<PlatformCollectionAssignment?> ClaimAsync(CancellationToken ct)
    {
        using var request = client.CreateWorkerRequest(HttpMethod.Post, "claim");
        using var response = await client.SendHeadersAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }
        await client.RequireSuccessAsync(request, response, ct);
        return await response.Content.ReadFromJsonAsync<PlatformCollectionAssignment>(WorkerProtocol.JsonOptions, ct)
            ?? throw new InvalidDataException("The coordinator returned an empty platform collection assignment.");
    }

    internal async Task<AudienceMedalCredentials> CredentialsAsync(PlatformCollectionAssignment lease, CancellationToken ct)
    {
        if (lease.Kind is not (PlatformCollectionAssignment.VIDEO_DIRECTORY or PlatformCollectionAssignment.VIDEO_COMMENTS or PlatformCollectionAssignment.VIDEO_REPLIES))
        {
            throw new InvalidDataException("This platform collection kind cannot request credentials.");
        }
        using var request = Request(HttpMethod.Get, lease, "credentials");
        using var response = await client.SendHeadersAsync(request, ct);
        await client.RequireSuccessAsync(request, response, ct);
        return await response.Content.ReadFromJsonAsync<AudienceMedalCredentials>(WorkerProtocol.JsonOptions, ct)
            ?? throw new InvalidDataException("The coordinator returned empty platform credentials.");
    }

    internal async Task CompleteAsync(PlatformCollectionAssignment lease, PlatformCollectionResult result, CancellationToken ct)
    {
        if (lease.AcceptsPageProgress && result.Status == "Complete" && result.HasMorePages())
        {
            result = result with { Status = "Running" };
        }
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

    private HttpRequestMessage Request(HttpMethod method, PlatformCollectionAssignment lease, string endpoint)
    {
        var request = client.CreateWorkerRequest(method, Uri.EscapeDataString(lease.JobId) + "/" + endpoint);
        request.Headers.Add("X-Platform-Lease-Token", lease.LeaseToken);
        return request;
    }

    public void Dispose() => client.Dispose();
}
