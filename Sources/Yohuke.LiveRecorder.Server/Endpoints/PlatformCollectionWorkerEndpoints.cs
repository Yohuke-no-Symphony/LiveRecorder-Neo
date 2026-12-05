using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Server.Transcoding;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>向已认证的运营分析节点提供平台采集租约。</summary>
public static class PlatformCollectionWorkerEndpoints
{
    private const int MAXIMUM_BODY_BYTES = 1024 * 1024;

    /// <summary>注册采集领取、受限账号凭据和结构化结果回传接口。</summary>
    public static void MapPlatformCollectionWorkerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/worker/analytics/collection/request-permit",
            async (HttpContext http, PlatformCollectionService collection, TimeProvider time, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "private, no-store";
                var token = http.Request.Headers["X-Collection-Lease-Token"].ToString();
                var cutoff = await collection.PermitRequestAsync(WorkerId(http), CredentialHash(http), token, ct);
                if (cutoff is not { } until)
                {
                    return Results.NoContent();
                }
                var seconds = Math.Max(1, Math.Ceiling((until - time.GetUtcNow().UtcDateTime).TotalSeconds));
                http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                http.Response.ContentLength = 0;
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            }).AllowAnonymous().WithMetadata(new WorkerApiEndpointMetadata()).AddEndpointFilter<WorkerApiAuthenticationFilter>();
        var api = endpoints.MapGroup("/api/worker/analytics/platform").AllowAnonymous()
            .WithMetadata(new WorkerApiEndpointMetadata()).AddEndpointFilter<WorkerApiAuthenticationFilter>();
        api.AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            http.Response.Headers.CacheControl = "private, no-store";
            if (http.Request.ContentLength > MAXIMUM_BODY_BYTES)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = MAXIMUM_BODY_BYTES;
            }
            return await next(invocation);
        });
        api.MapPost("/claim", async (HttpContext http, PlatformCollectionService collection, CancellationToken ct) =>
        {
            var lease = await collection.ClaimAsync(WorkerId(http), CredentialHash(http), ct);
            return lease is null ? Results.NoContent() : Results.Ok(lease);
        });
        api.MapGet("/{jobId}/credentials", async (string jobId, HttpContext http, PlatformCollectionService collection, CancellationToken ct) =>
            Results.Ok(await collection.CredentialsAsync(WorkerId(http), CredentialHash(http), jobId, LeaseToken(http, jobId), ct)));
        api.MapPost("/{jobId}/complete", async (string jobId, HttpContext http, PlatformCollectionService collection, CancellationToken ct) =>
        {
            var token = LeaseToken(http, jobId);
            if (!http.Request.HasJsonContentType())
            {
                throw Invalid();
            }
            PlatformCollectionResult result;
            try
            {
                result = await http.Request.ReadFromJsonAsync<PlatformCollectionResult>(cancellationToken: ct) ?? throw Invalid();
            }
            catch (JsonException)
            {
                throw Invalid();
            }
            await collection.CompleteAsync(WorkerId(http), CredentialHash(http), jobId, token, result, ct);
            return Results.NoContent();
        });
    }

    private static string WorkerId(HttpContext http) => http.Request.Headers["X-Worker-Id"].ToString();

    private static string CredentialHash(HttpContext http) =>
        TranscodeWorkerService.SecretHash(http.Request.Headers.Authorization.ToString()["Bearer ".Length..]);

    private static string LeaseToken(HttpContext http, string jobId)
    {
        var token = http.Request.Headers["X-Platform-Lease-Token"].ToString();
        return jobId.Length is > 0 and <= 128 && token.Length is > 0 and <= 256 ? token : throw Invalid();
    }

    private static InfrastructureException Invalid() => new(MessageCode.REQUEST_INVALID);
}
