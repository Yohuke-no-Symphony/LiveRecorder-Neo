using System.Security.Claims;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>提供直播复盘和运营报表间的权限约束跳转。</summary>
public static class OperationsAnalysisLinkEndpoints
{
    /// <summary>映射场次的运营日预填和报表的冻结场次来源。</summary>
    public static IEndpointRouteBuilder MapOperationsAnalysisLinkEndpoints(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api/operations-analytics").RequireAuthorization(UserPermissionNames.VIEW_LIVE_ARCHIVES,
            UserPermissionNames.VIEW_ANALYTICS, UserPermissionNames.VIEW_OPERATIONS_ANALYTICS);
        api.AddEndpointFilter((invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(invocation);
        });
        api.MapGet("/session-scope/{sessionId}", async (string sessionId, OperationsAnalysisLinks links, CancellationToken ct) =>
            Results.Ok(await links.SessionScopeAsync(sessionId, ct)));
        api.MapGet("/reports/{id}/sources", async (string id, int? page, bool? snapshot, HttpContext http,
            OperationsAnalysisLinks links, CancellationToken ct) =>
            Results.Ok(await links.SourcesAsync(id, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, page ?? 1, snapshot ?? false, ct)));
        return routes;
    }
}
