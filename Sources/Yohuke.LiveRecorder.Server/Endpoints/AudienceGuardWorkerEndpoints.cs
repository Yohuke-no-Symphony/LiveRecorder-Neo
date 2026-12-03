using Microsoft.AspNetCore.Http.Features;
using System.Text.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Server.Transcoding;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>为已认证的分析节点分配公开大航海榜单分页并接收受限结果。</summary>
public static class AudienceGuardWorkerEndpoints
{
    private const int MAX_PAGE_BYTES = 128 * 1024;

    /// <summary>映射无平台账号凭据的榜单领取与幂等完成接口。</summary>
    public static void MapAudienceGuardWorkerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api/worker/analytics/guards").AllowAnonymous()
            .WithMetadata(new WorkerApiEndpointMetadata()).AddEndpointFilter<WorkerApiAuthenticationFilter>();
        api.AddEndpointFilter(async (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            if (invocation.HttpContext.Request.ContentLength > MAX_PAGE_BYTES)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }
            if (invocation.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = MAX_PAGE_BYTES;
            }
            return await next(invocation);
        });
        api.MapPost("/claim", async (HttpContext http, AudienceGuardCollectionService samples, CancellationToken ct) =>
        {
            var lease = await samples.ClaimAsync(WorkerId(http), CredentialHash(http), ct);
            return lease is null ? Results.NoContent() : Results.Ok(lease);
        });
        api.MapPost("/{snapshotId}/complete", async (string snapshotId, HttpContext http,
            AudienceGuardCollectionService samples, CancellationToken ct) =>
        {
            var token = http.Request.Headers["X-Guard-Lease-Token"].ToString();
            if (token.Length is < 1 or > 256 || snapshotId.Length is < 1 or > 128 || !http.Request.HasJsonContentType())
            {
                throw new InfrastructureException(MessageCode.REQUEST_INVALID);
            }
            GuardRosterPage result;
            try
            {
                result = await http.Request.ReadFromJsonAsync<GuardRosterPage>(cancellationToken: ct)
                    ?? throw new InfrastructureException(MessageCode.REQUEST_INVALID);
            }
            catch (JsonException)
            {
                throw new InfrastructureException(MessageCode.REQUEST_INVALID);
            }
            await samples.CompleteAsync(WorkerId(http), CredentialHash(http), snapshotId, token, result, ct);
            return Results.NoContent();
        });
    }

    private static string WorkerId(HttpContext http) => http.Request.Headers["X-Worker-Id"].ToString();
    private static string CredentialHash(HttpContext http) =>
        TranscodeWorkerService.SecretHash(http.Request.Headers.Authorization.ToString()["Bearer ".Length..]);
}
