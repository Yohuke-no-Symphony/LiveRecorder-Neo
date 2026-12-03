using System.Security.Claims;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;
using Yohuke.LiveRecorder.Server.Contracts;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>接入共享主播目录的平台档案与采集操作。</summary>
public static class PlatformArchiveEndpoints
{
    /// <summary>映射主播平台快照、目录和独立采集控制。</summary>
    public static IEndpointRouteBuilder MapPlatformArchiveEndpoints(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api/archives/streamers/{streamerId}").RequireAuthorization();
        api.AddEndpointFilter((invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(invocation);
        });
        api.MapGet("/overview", async (string streamerId, int? days, string? timeZone,
            StreamerArchiveOverviewService overview, CancellationToken ct) => Results.Ok(await overview.ReadAsync(streamerId,
                days, timeZone, true, true, ct)))
            .RequireAuthorization(UserPermissionNames.VIEW_LIVE_ARCHIVES);
        var snapshots = api.MapGroup("").RequireAuthorization(UserPermissionNames.VIEW_LIVE_ARCHIVES);
        snapshots.MapGet("/snapshots", async (string streamerId, string kind, string? bvid, DateTimeOffset? fromUtc,
            DateTimeOffset? toUtc, int? page, PlatformArchiveService archives, TimeProvider clock, CancellationToken ct) =>
            Results.Ok(await archives.ReadAsync(streamerId, kind, bvid, fromUtc?.UtcDateTime, toUtc?.UtcDateTime,
                page ?? 1, clock.GetUtcNow().UtcDateTime, ct)));
        snapshots.MapGet("/snapshots/compare", async (string streamerId, string kind, string? bvid, string beforeId, string afterId,
            PlatformArchiveService archives, TimeProvider clock, CancellationToken ct) =>
            Results.Ok(await archives.CompareAsync(streamerId, kind, bvid, beforeId, afterId, clock.GetUtcNow().UtcDateTime, ct)));
        snapshots.MapGet("/snapshots/{snapshotId}/audience", async (string streamerId, string snapshotId, string kind,
            int? page, int? pageSize, string? sortBy, string? sortOrder, PlatformArchiveService archives, TimeProvider clock, CancellationToken ct) =>
            Results.Ok(await archives.AudienceAsync(streamerId, kind, snapshotId, page ?? 1, clock.GetUtcNow().UtcDateTime,
                ct, sortBy, sortOrder, pageSize)));
        snapshots.MapGet("/videos/{bvid}/comments", async (string streamerId, string bvid, string? rootRpid, int? page,
            VideoCommentArchive comments, TimeProvider clock, CancellationToken ct) =>
            Results.Ok(await comments.ThreadAsync(streamerId, bvid, rootRpid, page ?? 1, clock.GetUtcNow().UtcDateTime, ct)));
        snapshots.MapGet("/videos", async (string streamerId, int? page, string? query, string? bvid,
            PlatformArchiveService archives, TimeProvider clock, CancellationToken ct) =>
            Results.Ok(await archives.VideosAsync(streamerId, page ?? 1, clock.GetUtcNow().UtcDateTime, ct, query: query, bvid: bvid)));

        var cleanup = api.MapGroup("/cleanup").RequireAuthorization(UserPermissionNames.VIEW_LIVE_ARCHIVES,
            UserPermissionNames.PURGE_LIVE_ARCHIVES);
        cleanup.MapPost("/preview", async (string streamerId, PlatformArchiveCleanupRequest request,
            PlatformArchiveCleanupService service, CancellationToken ct) => Results.Ok(new
            {
                Count = await service.RunAsync(streamerId, request.Kind, request.All, request.BeforeUtc, preview: true, ct)
            }));
        cleanup.MapPost("", async (string streamerId, PlatformArchiveCleanupRequest request,
            PlatformArchiveCleanupService service, CancellationToken ct) => Results.Ok(new
            {
                Count = await service.RunAsync(streamerId, request.Kind, request.All, request.BeforeUtc, preview: false, ct, request.ExpectedCount)
            }));

        var management = api.MapGroup("/collection").RequireAuthorization(UserPermissionNames.MANAGE_ARCHIVE_COLLECTION);
        management.MapGet("", ReadAsync);
        management.MapPut("", async (string streamerId, PlatformCollectionToggle request, PlatformCollectionService service, CancellationToken ct) =>
        {
            await service.SetEnabledAsync(streamerId, request.Enabled, ct);
            return await ReadAsync(streamerId, service, ct);
        });
        management.MapPut("/automatic/{kind}", async (string streamerId, string kind, PlatformCollectionToggle request,
            PlatformCollectionService service, CancellationToken ct) =>
            FormatStatus(await service.SetAutomaticAsync(streamerId, kind, request.Enabled, ct)));
        management.MapPost("/refresh", async (string streamerId, PlatformCollectionRefresh request, PlatformCollectionService service,
            ClaimsPrincipal user, CancellationToken ct) =>
        {
            await service.QueueAsync(streamerId, request.Kind, ct,
                TaskProvenance.User(user.FindFirstValue(ClaimTypes.NameIdentifier)!, user.Identity?.Name ?? ""));
            return await ReadAsync(streamerId, service, ct);
        });
        return routes;
    }

    private static async Task<IResult> ReadAsync(string streamerId, PlatformCollectionService service, CancellationToken ct)
    {
        return FormatStatus(await service.ReadStatusAsync(streamerId, ct));
    }

    private static IResult FormatStatus(PlatformCollectionStatus status) => Results.Ok(new
    {
        status.Enabled,
        Jobs = status.Kinds.Select(item => new { item.Kind, Status = item.State, item.DueAtUtc, item.ObservedAtUtc,
            item.Error, item.AutomaticEnabled })
    });
}
