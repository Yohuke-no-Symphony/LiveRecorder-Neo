using System.Security.Claims;
using Yohuke.LiveRecorder.Domain;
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
        jobs.MapGet("/current", (AudienceMedalCollectionService service, CancellationToken ct) => DetailAsync(null, service, ct));
        jobs.MapGet("/{id}", (string id, AudienceMedalCollectionService service, CancellationToken ct) => DetailAsync(id, service, ct));
        jobs.MapPost("", (AudienceMedalAccountRequest? body, ClaimsPrincipal user, AudienceMedalCollectionService service, CancellationToken ct) =>
            UpdatedAsync(service.QueueAllAsync(body?.AccountId, ct, body?.WorkerId, user.FindFirstValue(ClaimTypes.NameIdentifier)), service, ct));
        jobs.MapPost("/{id}/resume", (string id, AudienceMedalAccountRequest? body, AudienceMedalCollectionService service, CancellationToken ct) =>
            UpdatedAsync(service.ResumeAsync(id, body?.AccountId, ct), service, ct));
        jobs.MapPost("/{id}/cancel", (string id, AudienceMedalCollectionService service, CancellationToken ct) =>
            UpdatedAsync(service.CancelAsync(id, ct), service, ct));
        return endpoints;
    }

    private static async Task<IResult> DetailAsync(string? id, AudienceMedalCollectionService service, CancellationToken ct)
    {
        var (job, cooldownUntilUtc) = await service.ReadJobAsync(id, ct);
        return Results.Ok(new { Job = job is null ? null : new AudienceMedalManagementJobProgress(job), CooldownUntilUtc = cooldownUntilUtc });
    }

    private static async Task<IResult> UpdatedAsync(Task<AudienceMedalJob> operation, AudienceMedalCollectionService service, CancellationToken ct)
    {
        var job = await operation;
        await service.RefreshWaitingAsync([job], ct);
        return Results.Ok(new AudienceMedalManagementJobProgress(job));
    }
}
