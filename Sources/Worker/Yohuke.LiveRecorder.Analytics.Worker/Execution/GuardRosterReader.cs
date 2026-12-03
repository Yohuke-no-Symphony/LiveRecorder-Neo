using System.Globalization;
using System.Net;
using System.Text.Json;
using Yohuke.DanmuCore.Apis;
using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class GuardRosterReader(HttpMessageHandler? handler = null) : IDisposable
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
        MaxResponseContentBufferSize = 1024 * 1024
    };

    internal async Task<GuardRosterPage> ReadAsync(GuardRosterAssignment assignment, CancellationToken ct)
    {
        if (assignment.RoomId <= 0 || assignment.Page is < 1 or > GuardRosterAssignment.MAX_PAGES ||
            !long.TryParse(assignment.StreamerUid, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) || uid <= 0 ||
            uid.ToString(CultureInfo.InvariantCulture) != assignment.StreamerUid)
        {
            throw new InvalidDataException("The coordinator returned an invalid guard roster assignment.");
        }
        var uri = string.Create(CultureInfo.InvariantCulture,
            $"https://api.live.bilibili.com/xlive/app-room/v2/guardTab/topListNew?roomid={assignment.RoomId}&ruid={assignment.StreamerUid}&page={assignment.Page}&typ=1&page_size={GuardRosterAssignment.PAGE_SIZE}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Referrer = new("https://live.bilibili.com/");
        request.Headers.UserAgent.ParseAdd(BaseApi.DEFAULT_USER_AGENT);
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.PreconditionFailed)
            {
                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow);
                return new("RateLimited", assignment.Page, null, null, [], RetryAfterSeconds: delay is null ? null :
                    (int)Math.Clamp(Math.Ceiling(delay.Value.TotalSeconds), 0, 86400));
            }
            if (!response.IsSuccessStatusCode)
            {
                return new("Failed", assignment.Page, null, null, [], "HttpError");
            }
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return GuardRosterParser.Parse(body.RootElement, assignment);
        }
        catch (JsonException)
        {
            return new("Failed", assignment.Page, null, null, [], "InvalidResponse");
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or IOException or OperationCanceledException)
        {
            return new("Failed", assignment.Page, null, null, [], "RequestFailed");
        }
    }

    public void Dispose() => client.Dispose();
}
