using System.Security.Claims;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Server.Contracts;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>提供运营报告内冻结的粉丝牌统计及限定观众的按需采集。</summary>
public static class OperationsMedalEndpoints
{
    /// <summary>注册粉丝牌读取、采集及进度端点。</summary>
    public static IEndpointRouteBuilder MapOperationsMedalEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api/operations-analytics/reports/{id}/medals")
            .RequireAuthorization(UserPermissionNames.VIEW_OPERATIONS_ANALYTICS, UserPermissionNames.VIEW_ARCHIVE_SNAPSHOTS)
            .RequireAuthorization(policy => policy.RequireAssertion(context =>
                UserPermissionNames.IsGranted(context.User, UserPermissionNames.VIEW_RECORDINGS) ||
                UserPermissionNames.IsGranted(context.User, UserPermissionNames.VIEW_LIVE_ARCHIVES)))
            .AddEndpointFilter(OperationsAnalyticsEndpoints.RequireArchiveForCurrentScope);
        api.AddEndpointFilter(async (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(invocation);
        });
        api.MapGet("", async (string id, bool? snapshot, ClaimsPrincipal user, OperationsMedalAnalyticsService service, CancellationToken ct) =>
            Results.Ok(await service.ReadAsync(id, user.FindFirstValue(ClaimTypes.NameIdentifier)!, ct, snapshot ?? false)));
        api.MapPost("/sync", async (string id, bool? snapshot, ClaimsPrincipal user, OperationsMedalAnalyticsService service, CancellationToken ct) =>
            Results.Accepted(value: new OperationsMedalJobProgress(
                await service.QueueAsync(id, user.FindFirstValue(ClaimTypes.NameIdentifier)!, ct, snapshot ?? false))))
            .RequireAuthorization(UserPermissionNames.MANAGE_ARCHIVE_COLLECTION);
        api.MapGet("/sync", async (string id, bool? snapshot, ClaimsPrincipal user, OperationsMedalAnalyticsService service, CancellationToken ct) =>
        {
            var job = await service.StatusAsync(id, user.FindFirstValue(ClaimTypes.NameIdentifier)!, ct, snapshot ?? false);
            return job is null ? Results.NoContent() : Results.Ok(new OperationsMedalJobProgress(job));
        }).RequireAuthorization(UserPermissionNames.MANAGE_ARCHIVE_COLLECTION);
        return endpoints;
    }
}
