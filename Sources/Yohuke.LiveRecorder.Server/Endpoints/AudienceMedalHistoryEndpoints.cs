using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>提供当前可见观众的历史勋章观测和两次观测的差异。</summary>
public static class AudienceMedalHistoryEndpoints
{
    /// <summary>注册受运营分析权限约束的历史查询。</summary>
    public static void MapAudienceMedalHistoryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/operations-analytics/audience/{uid}/medals")
            .RequireAuthorization(UserPermissionNames.VIEW_OPERATIONS_ANALYTICS, UserPermissionNames.VIEW_ARCHIVE_SNAPSHOTS,
                UserPermissionNames.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE);
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(context);
        });
        group.MapGet("", async (string uid, int? page, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, string? streamerUid,
            AudienceMedalHistoryService history, TimeProvider clock, CancellationToken ct) =>
            Results.Ok(await history.ReadAsync(uid, page ?? 1, clock.GetUtcNow().UtcDateTime,
                fromUtc?.UtcDateTime, toUtc?.UtcDateTime, streamerUid, ct)));
        group.MapGet("/compare", async (string uid, string beforeId, string afterId, AudienceMedalHistoryService history,
            TimeProvider clock, CancellationToken ct) =>
            Results.Ok(await history.CompareAsync(uid, beforeId, afterId, clock.GetUtcNow().UtcDateTime, ct)));
        group.MapGet("/timeline", async (string uid, AudienceMedalHistoryService history, TimeProvider clock, CancellationToken ct) =>
            Results.Ok(await history.ReadTimelineAsync(uid, clock.GetUtcNow().UtcDateTime, ct)));
        group.MapGet("/observations/{snapshotId}", async (string uid, string snapshotId, AudienceMedalHistoryService history,
            TimeProvider clock, CancellationToken ct) =>
            Results.Ok((await history.ReadObservationAsync(uid, snapshotId, clock.GetUtcNow().UtcDateTime, ct)).Item));
    }
}
