using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Server.Transcoding;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>按分析节点的可撤销身份分配粉丝牌采样并接收观测。</summary>
public static class AudienceMedalWorkerEndpoints
{
    /// <summary>注册采样领取、单次凭据读取和完成接口。</summary>
    public static void MapAudienceMedalWorkerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api/worker/analytics/medals").AllowAnonymous()
            .WithMetadata(new WorkerApiEndpointMetadata()).AddEndpointFilter<WorkerApiAuthenticationFilter>();
        api.AddEndpointFilter(async (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(invocation);
        });
        api.MapPost("/claim", async (HttpContext http, AudienceMedalCollectionService samples, CancellationToken ct) =>
        {
            var lease = await samples.ClaimAsync(WorkerId(http), CredentialHash(http), ct);
            return lease is null ? Results.NoContent() : Results.Ok(lease);
        });
        api.MapGet("/{jobId}/credentials", async (string jobId, HttpContext http, AudienceMedalCollectionService samples,
            CancellationToken ct) => Results.Ok(await samples.ReadCredentialsAsync(WorkerId(http), CredentialHash(http), jobId, Token(http), ct)));
        api.MapPost("/{jobId}/complete", async (string jobId, AudienceMedalWorkerResult result, HttpContext http,
            AudienceMedalCollectionService samples, CancellationToken ct) =>
        {
            await samples.CompleteAsync(WorkerId(http), CredentialHash(http), jobId, Token(http), result, ct);
            return Results.NoContent();
        });
    }

    private static string WorkerId(HttpContext http) => http.Request.Headers["X-Worker-Id"].ToString();
    private static string CredentialHash(HttpContext http) =>
        TranscodeWorkerService.SecretHash(http.Request.Headers.Authorization.ToString()["Bearer ".Length..]);

    private static string Token(HttpContext http)
    {
        var token = http.Request.Headers["X-Medal-Lease-Token"].ToString();
        return token.Length is > 0 and <= 256 ? token : throw new InfrastructureException(MessageCode.REQUEST_INVALID);
    }
}
