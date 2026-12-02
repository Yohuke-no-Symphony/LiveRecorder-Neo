using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Server.Contracts;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>管理员查看、启动、恢复及停止公开勋章墙采集。</summary>
public static class AudienceMedalManagementEndpoints
{
    /// <summary>注册勋章墙后台任务管理接口。</summary>
    public static IEndpointRouteBuilder MapAudienceMedalManagement(this IEndpointRouteBuilder endpoints)
    {
        var jobs = endpoints.MapGroup("/api/settings/audience-medals/jobs")
            .RequireAuthorization(policy => policy.RequireRole("Admin"));
        jobs.MapGet("", async (AudienceMedalCollectionService service, CancellationToken ct) =>
            Results.Ok(await service.StatusAsync(ct)));
        jobs.MapPost("", async (AudienceMedalAccountRequest? body, AudienceMedalCollectionService service, CancellationToken ct) =>
            Results.Ok(await service.QueueAllAsync(body?.AccountId, ct, body?.WorkerId)));
        jobs.MapPost("/{id}/resume", async (string id, AudienceMedalAccountRequest? body, AudienceMedalCollectionService service, CancellationToken ct) =>
            Results.Ok(await service.ResumeAsync(id, body?.AccountId, ct)));
        jobs.MapPost("/{id}/cancel", async (string id, AudienceMedalCollectionService service, CancellationToken ct) =>
            Results.Ok(await service.CancelAsync(id, ct)));
        return endpoints;
    }
}
