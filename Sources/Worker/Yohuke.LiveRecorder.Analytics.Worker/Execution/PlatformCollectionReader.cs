using System.Globalization;
using System.Net;
using System.Text.Json;
using Yohuke.DanmuCore.Apis;
using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class PlatformCollectionReader : IDisposable
{
    private readonly PlatformCollectionRateHandler requests;
    private readonly HttpClient client;
    private readonly BilibiliWbiSigner signer;
    private readonly SemaphoreSlim readGate = new(1, 1);

    internal PlatformCollectionReader(HttpMessageHandler? handler = null)
    {
        requests = new(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        });
        client = new(requests) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 2 * 1024 * 1024 };
        signer = new(Timeout.InfiniteTimeSpan, client);
    }

    internal async Task<PlatformCollectionResult> ReadAsync(PlatformCollectionAssignment assignment,
        AudienceMedalCredentials? credentials, CancellationToken ct, Action<string>? log = null)
    {
        Validate(assignment);
        await readGate.WaitAsync(ct);
        try
        {
            requests.Configure(assignment.RequestIntervalSeconds, assignment.LeaseUntilUtc);
            return await ReadCoreAsync(assignment, credentials, ct, log);
        }
        finally
        {
            readGate.Release();
        }
    }

    private async Task<PlatformCollectionResult> ReadCoreAsync(PlatformCollectionAssignment assignment,
        AudienceMedalCredentials? credentials, CancellationToken ct, Action<string>? log)
    {
        var observed = DateTime.UtcNow;
        var stage = "read";
        try
        {
            var comments = assignment.Kind is PlatformCollectionAssignment.VIDEO_COMMENTS or PlatformCollectionAssignment.VIDEO_REPLIES;
            var needsAccount = comments || assignment.Kind == PlatformCollectionAssignment.VIDEO_DIRECTORY;
            if (needsAccount && (credentials is null || string.IsNullOrWhiteSpace(credentials.Cookie) ||
                credentials.Cookie.Contains('\r') || credentials.Cookie.Contains('\n')))
            {
                return Failed(assignment, observed, "AccountUnavailable");
            }
            string uri;
            switch (assignment.Kind)
            {
                case PlatformCollectionAssignment.FOLLOWERS:
                    uri = "https://api.bilibili.com/x/web-interface/card?mid=" + assignment.StreamerUid;
                    break;
                case PlatformCollectionAssignment.VIDEO_DIRECTORY:
                    stage = "WBI signing keys";
                    uri = await SignedUriAsync("https://api.bilibili.com/x/space/wbi/arc/search", new()
                    {
                        ["mid"] = assignment.StreamerUid,
                        ["pn"] = assignment.Page,
                        ["ps"] = assignment.PageSize,
                        ["tid"] = 0,
                        ["order"] = "pubdate",
                        ["platform"] = "web",
                        ["web_location"] = "1550101"
                    }, ct);
                    break;
                case PlatformCollectionAssignment.VIDEO_STATISTICS:
                    uri = "https://api.bilibili.com/x/web-interface/view?bvid=" + Uri.EscapeDataString(assignment.Bvid!);
                    break;
                case PlatformCollectionAssignment.VIDEO_COMMENTS:
                    stage = "WBI signing keys";
                    uri = await SignedUriAsync("https://api.bilibili.com/x/v2/reply/wbi/main",
                        PlatformCommentParser.RootParameters(assignment), ct);
                    break;
                case PlatformCollectionAssignment.VIDEO_REPLIES:
                    uri = FormattableString.Invariant($"https://api.bilibili.com/x/v2/reply/reply?type=1&oid={assignment.Aid}&root={assignment.RootRpid}&pn={assignment.Page}&ps={assignment.PageSize}");
                    break;
                default:
                    throw new InvalidDataException("Unsupported platform collection kind.");
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Referrer = comments ? new("https://www.bilibili.com/video/" + assignment.Bvid) :
                new("https://space.bilibili.com/" + assignment.StreamerUid);
            request.Headers.UserAgent.ParseAdd(BaseApi.DEFAULT_USER_AGENT);
            if (needsAccount)
            {
                request.Headers.TryAddWithoutValidation("Cookie", ApiCookieHelper.CreateBilibiliCookie(credentials!.Cookie));
            }
            stage = "data response";
            observed = DateTime.UtcNow;
            using var response = await client.SendAsync(request, ct);
            observed = DateTime.UtcNow;
            if (!response.IsSuccessStatusCode)
            {
                log?.Invoke($"Platform collection ({assignment.Kind}, {stage}): HTTP {(int)response.StatusCode}.");
            }
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.PreconditionFailed)
            {
                return new("RateLimited", assignment.Kind, observed, Error: "PlatformCooldown", RetryAfterSeconds: requests.RetryAfterSeconds);
            }
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone && assignment.Kind == PlatformCollectionAssignment.VIDEO_STATISTICS)
            {
                return new("Unavailable", assignment.Kind, observed, Error: "VideoUnavailable");
            }
            if (comments && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden)
            {
                return new("Unavailable", assignment.Kind, observed, Error: "VisibilityUnavailable");
            }
            if (!response.IsSuccessStatusCode)
            {
                return Failed(assignment, observed, "HttpError");
            }
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            string? invalidField = null;
            var result = PlatformCollectionParser.Parse(document.RootElement, assignment, observed, field => invalidField = field);
            if (result.Status is "Failed" or "RateLimited" or "Unavailable")
            {
                var code = PlatformCollectionJson.Number(document.RootElement, "code")?.ToString(CultureInfo.InvariantCulture) ?? "missing";
                var fieldDetail = invalidField is null ? "" : $" (field: {invalidField})";
                log?.Invoke($"Platform collection ({assignment.Kind}, {stage}): API code {code}, {result.Error}{fieldDetail}.");
            }
            return result;
        }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.PreconditionFailed)
        {
            log?.Invoke($"Platform collection ({assignment.Kind}, {stage}): HTTP {(int)error.StatusCode.Value}.");
            return new("RateLimited", assignment.Kind, observed, Error: "PlatformCooldown", RetryAfterSeconds: requests.RetryAfterSeconds);
        }
        catch (TimeoutException)
        {
            return Failed(assignment, observed, "RequestIntervalExceedsLease");
        }
        catch (Exception error) when (error is JsonException or Newtonsoft.Json.JsonException or InvalidOperationException)
        {
            log?.Invoke($"Platform collection ({assignment.Kind}, {stage}): {error.GetType().Name}.");
            return Failed(assignment, observed, "InvalidResponse");
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or IOException or OperationCanceledException)
        {
            return Failed(assignment, observed, "RequestFailed");
        }
    }

    private async Task<string> SignedUriAsync(string endpoint, Dictionary<string, object?> values, CancellationToken ct)
    {
        // The WBI digest includes the encoded query, including the JSON pagination offset.
        var encoded = values.ToDictionary(pair => pair.Key, pair => (object?)Uri.EscapeDataString(
            Convert.ToString(pair.Value, CultureInfo.InvariantCulture) ?? ""));
        var parameters = await signer.FillAsync(encoded, ct);
        return endpoint + "?" + string.Join("&", parameters.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Convert.ToString(pair.Value, CultureInfo.InvariantCulture)));
    }

    private static PlatformCollectionResult Failed(PlatformCollectionAssignment assignment, DateTime observed, string error) =>
        new("Failed", assignment.Kind, observed, Error: error);

    private static void Validate(PlatformCollectionAssignment assignment)
    {
        if (!long.TryParse(assignment.StreamerUid, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) || uid <= 0 ||
            uid.ToString(CultureInfo.InvariantCulture) != assignment.StreamerUid || assignment.Page < 1 ||
            assignment.PageSize is < 1 or > PlatformCollectionAssignment.MAX_PAGE_SIZE ||
            !double.IsFinite(assignment.RequestIntervalSeconds) || assignment.RequestIntervalSeconds is < 0.1 or > 86400 ||
            assignment.Kind is not (PlatformCollectionAssignment.FOLLOWERS or PlatformCollectionAssignment.VIDEO_DIRECTORY or
                PlatformCollectionAssignment.VIDEO_STATISTICS or PlatformCollectionAssignment.VIDEO_COMMENTS or PlatformCollectionAssignment.VIDEO_REPLIES) ||
            assignment.Kind is PlatformCollectionAssignment.VIDEO_COMMENTS or PlatformCollectionAssignment.VIDEO_REPLIES && !PlatformCommentParser.ValidAssignment(assignment) ||
            assignment.Kind == PlatformCollectionAssignment.VIDEO_STATISTICS && !PlatformCollectionJson.IsBvid(assignment.Bvid))
        {
            throw new InvalidDataException("The coordinator returned an invalid platform collection assignment.");
        }
    }

    public void Dispose()
    {
        signer.Dispose();
        client.Dispose();
        readGate.Dispose();
    }
}
