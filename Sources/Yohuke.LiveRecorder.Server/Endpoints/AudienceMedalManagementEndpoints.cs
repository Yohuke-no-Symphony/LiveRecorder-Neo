using System.Security.Claims;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Server.Contracts;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>查看、启动、恢复及停止公开勋章墙采集。</summary>
public static class AudienceMedalManagementEndpoints
{
    /// <summary>注册勋章墙后台任务管理接口。</summary>
    public static IEndpointRouteBuilder MapAudienceMedalManagement(this IEndpointRouteBuilder endpoints)
    {
        var jobs = endpoints.MapGroup("/api/settings/audience-medals/jobs")
            .RequireAuthorization(policy => policy.RequireRole("Admin"));
        jobs.MapGet("", async (AudienceMedalCollectionService service, CancellationToken ct) =>
            Results.Ok(await service.StatusAsync(ct)));
        MapJobs(jobs);
        var collection = endpoints.MapGroup("/api/collection/audience-medals/jobs")
            .RequireAuthorization(UserPermissionNames.MANAGE_ARCHIVE_COLLECTION);
        collection.AddEndpointFilter((invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(invocation);
        });
        MapJobs(collection);
        return endpoints;
    }

    private static void MapJobs(RouteGroupBuilder jobs)
    {
        jobs.MapGet("/current", (AudienceMedalCollectionService service, CancellationToken ct) => DetailAsync(null, service, ct));
        jobs.MapGet("/{id}", async (string id, ClaimsPrincipal user, AudienceMedalCollectionService service, CancellationToken ct) =>
        {
            var (job, cooldown) = await service.ReadJobAsync(id, ct);
            return CanManage(job, user) ? JobDetail(job, cooldown) : Results.NotFound();
        });
        jobs.MapPost("", (AudienceMedalAccountRequest? body, ClaimsPrincipal user, AudienceMedalCollectionService service, CancellationToken ct) =>
            UpdatedAsync(service.QueueAllAsync(body?.AccountId, ct, body?.WorkerId, user.FindFirstValue(ClaimTypes.NameIdentifier)), service, ct));
        jobs.MapPost("/{id}/resume", async (string id, AudienceMedalAccountRequest? body, ClaimsPrincipal user,
            AudienceMedalCollectionService service, CancellationToken ct) =>
            await HasAccessAsync(id, user, service, ct) ? await UpdatedAsync(service.ResumeAsync(id, body?.AccountId, ct), service, ct) : Results.NotFound());
        jobs.MapPost("/{id}/cancel", async (string id, ClaimsPrincipal user, AudienceMedalCollectionService service, CancellationToken ct) =>
            await HasAccessAsync(id, user, service, ct) ? await UpdatedAsync(service.CancelAsync(id, ct), service, ct) : Results.NotFound());
    }

    private static async Task<IResult> DetailAsync(string? id, AudienceMedalCollectionService service, CancellationToken ct)
    {
        var (job, cooldownUntilUtc) = await service.ReadJobAsync(id, ct);
        return JobDetail(job, cooldownUntilUtc);
    }

    private static IResult JobDetail(AudienceMedalJob? job, DateTime? cooldownUntilUtc) =>
        Results.Ok(new { Job = job is null ? null : new AudienceMedalManagementJobProgress(job), CooldownUntilUtc = cooldownUntilUtc });

    private static bool CanManage(AudienceMedalJob? job, ClaimsPrincipal user) => user.IsInRole("Admin") || job?.Kind == "All";

    private static async Task<bool> HasAccessAsync(string id, ClaimsPrincipal user, AudienceMedalCollectionService service, CancellationToken ct) =>
        user.IsInRole("Admin") || CanManage((await service.ReadJobAsync(id, ct)).Job, user);

    private static async Task<IResult> UpdatedAsync(Task<AudienceMedalJob> operation, AudienceMedalCollectionService service, CancellationToken ct)
    {
        var job = await operation;
        await service.RefreshWaitingAsync([job], ct);
        return Results.Ok(new AudienceMedalManagementJobProgress(job));
    }
}
