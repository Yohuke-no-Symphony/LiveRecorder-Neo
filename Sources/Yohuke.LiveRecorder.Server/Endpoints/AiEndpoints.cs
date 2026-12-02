using System.Security.Claims;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Server.Contracts;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>提供播放器的 AI 直播标记和任务管理接口。</summary>
public static class AiEndpoints
{
    /// <summary>注册直播标记的查看、生成和取消端点。</summary>
    public static IEndpointRouteBuilder MapAiEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api").RequireAuthorization(UserPermissionNames.VIEW_RECORDINGS);
        api.MapGet("/ai/jobs", async (AiAnalysisService service, CancellationToken ct) => Results.Ok(await service.ListAsync(ct)));
        api.MapGet("/sessions/{id}/ai-live-markers", async (string id, HttpContext http, AiAnalysisService service, CancellationToken ct) =>
            Results.Ok(await service.GetAsync(id, AiJobPurposes.LIVE_MARKERS, Has(http, UserPermissionNames.GENERATE_LIVE_MARKERS), ct)));
        api.MapPost("/sessions/{id}/ai-live-markers", async (string id, CreateAiAnalysisRequest request, HttpContext http, AiAnalysisService service, CancellationToken ct) =>
            Results.Ok(await service.CreateAsync(id, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, http.User.Identity?.Name ?? "", AiJobPurposes.LIVE_MARKERS, request.Force, ct)))
            .RequireAuthorization(UserPermissionNames.GENERATE_LIVE_MARKERS);
        api.MapPost("/ai/jobs/{id}/cancel", async (string id, HttpContext http, AiAnalysisService service, CancellationToken ct) =>
        {
            await service.CancelAsync(id, Has(http, UserPermissionNames.GENERATE_LIVE_MARKERS), ct);
            return Results.NoContent();
        });
        return endpoints;
    }

    private static bool Has(HttpContext http, string permission) => http.User.IsInRole("Admin") || http.User.HasClaim(UserPermissionNames.CLAIM_TYPE, permission);
}
