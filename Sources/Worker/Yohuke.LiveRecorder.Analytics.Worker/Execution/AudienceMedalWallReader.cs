using System.Globalization;
using System.Net;
using System.Text.Json;
using Yohuke.DanmuCore.Apis;
using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class AudienceMedalWallReader(HttpMessageHandler? handler = null) : IDisposable
{
    private readonly HttpClient client = new(handler ?? new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    {
        Timeout = TimeSpan.FromSeconds(20),
        MaxResponseContentBufferSize = 4 * 1024 * 1024
    };

    internal async Task<AudienceMedalWorkerResult> ReadAsync(string uid, AudienceMedalCredentials credentials, CancellationToken ct)
    {
        if (!long.TryParse(uid, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
            value <= 0 || value.ToString(CultureInfo.InvariantCulture) != uid)
        {
            throw new InvalidDataException("The coordinator returned an invalid audience UID.");
        }
        if (string.IsNullOrWhiteSpace(credentials.Cookie) || credentials.Cookie.Contains('\r') || credentials.Cookie.Contains('\n'))
        {
            return new("AccountUnavailable", []);
        }
        using var request = new HttpRequestMessage(HttpMethod.Get,
            "https://api.live.bilibili.com/xlive/web-ucenter/user/MedalWall?target_id=" + uid);
        request.Headers.Referrer = new Uri("https://live.bilibili.com/");
        request.Headers.Add("Origin", "https://live.bilibili.com");
        request.Headers.TryAddWithoutValidation("Cookie", credentials.Cookie);
        request.Headers.UserAgent.ParseAdd(BaseApi.DEFAULT_USER_AGENT);
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new("AccountUnavailable", []);
            }
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.PreconditionFailed)
            {
                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow);
                return new("RateLimited", [], RetryAfterSeconds: delay is null ? null :
                    (int)Math.Clamp(Math.Ceiling(delay.Value.TotalSeconds), 0, int.MaxValue));
            }
            if (!response.IsSuccessStatusCode)
            {
                return new("Failed", [], "HttpError");
            }
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return AudienceMedalWallParser.Parse(body.RootElement, uid, credentials.AccountUid == uid);
        }
        catch (JsonException)
        {
            return new("Failed", [], "InvalidResponse");
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or IOException or OperationCanceledException)
        {
            return new("Failed", [], "RequestFailed");
        }
    }

    public void Dispose() => client.Dispose();
}
