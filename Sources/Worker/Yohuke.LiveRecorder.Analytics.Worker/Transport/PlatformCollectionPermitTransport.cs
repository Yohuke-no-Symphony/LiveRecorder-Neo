using System.Net;
using Yohuke.LiveRecorder.Analytics.Worker.Execution;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Transport;

internal sealed class PlatformCollectionPermitTransport(WorkerConnectionOptions options, HttpMessageHandler? handler = null) : IDisposable
{
    private readonly WorkerTransferClient client = new(options, "api/worker/analytics/collection", handler: handler);

    internal async Task AuthorizeAsync(string token, CancellationToken ct)
    {
        using var request = client.CreateWorkerRequest(HttpMethod.Post, "request-permit");
        request.Headers.Add("X-Collection-Lease-Token", token);
        try
        {
            using var response = await client.SendHeadersAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests)
            {
                throw new PlatformCollectionPermitException();
            }
            await client.RequireSuccessAsync(request, response, ct);
            if (response.StatusCode != HttpStatusCode.NoContent)
            {
                throw new InvalidDataException("The coordinator returned an unexpected response to a platform request permit.");
            }
        }
        catch (WorkerLeaseLostException)
        {
            throw new PlatformCollectionPermitException();
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            throw new PlatformCollectionPermitException(error);
        }
    }

    public void Dispose() => client.Dispose();
}
