using System.Security.Claims;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Server.Contracts;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>提供用户专属的总体直播运营分析接口。</summary>
public static class OperationsAnalyticsEndpoints
{
    /// <summary>注册房间目录、报表历史、用户排行和定向用户查找。</summary>
    public static IEndpointRouteBuilder MapOperationsAnalyticsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api/operations-analytics")
            .RequireAuthorization(UserPermissionNames.VIEW_OPERATIONS_ANALYTICS)
            .RequireAuthorization(policy => policy.RequireAssertion(context =>
                UserPermissionNames.IsGranted(context.User, UserPermissionNames.VIEW_RECORDINGS) ||
                UserPermissionNames.IsGranted(context.User, UserPermissionNames.VIEW_LIVE_ARCHIVES)));
        api.AddEndpointFilter(async (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(invocation);
        });
        api.MapGet("/rooms", async (OperationsAnalyticsReportService reports, CancellationToken ct) =>
            Results.Ok(await reports.RoomsAsync(ct)));
        api.MapGet("/presets", async (HttpContext http, OperationsAnalyticsPresetService presets, CancellationToken ct) =>
            Results.Ok(await presets.ReadAsync(UserId(http), ct)));
        api.MapPost("/presets", async (OperationsAnalyticsPresetRequest request, HttpContext http, OperationsAnalyticsPresetService presets,
            CancellationToken ct) => Results.Ok(await presets.CreateAsync(UserId(http), request, ct)));
        api.MapPut("/presets/{id}", async (string id, OperationsAnalyticsPresetRequest request, HttpContext http,
            OperationsAnalyticsPresetService presets, CancellationToken ct) => Results.Ok(await presets.UpdateAsync(UserId(http), id, request, ct)));
        api.MapDelete("/presets/{id}", async (string id, HttpContext http, OperationsAnalyticsPresetService presets, CancellationToken ct) =>
        {
            await presets.DeleteAsync(UserId(http), id, ct);
            return Results.NoContent();
        });
        api.MapGet("/reports", async ([AsParameters] OperationsAnalyticsHistoryQuery query, HttpContext http,
            OperationsAnalyticsHistoryService history, CancellationToken ct) => Results.Ok(await history.ListAsync(UserId(http), query, ct)));
        api.MapGet("/reports/filter-options", async (string type, string? q, int? page, HttpContext http,
            OperationsAnalyticsHistoryService history, CancellationToken ct) =>
            Results.Ok(await history.FilterOptionsAsync(UserId(http), type, q, page ?? 1, ct)));
        api.MapPost("/reports", async (OperationsAnalyticsQuery query, HttpContext http, OperationsAnalyticsReportService reports, CancellationToken ct) =>
        {
            var status = await reports.CreateAsync(query, UserId(http), http.User.Identity?.Name ?? "", ct);
            return Results.Accepted($"/api/operations-analytics/reports/{status.Id}", status);
        }).RequireAuthorization(UserPermissionNames.VIEW_LIVE_ARCHIVES);
        api.MapGet("/reports/{id}", async (string id, bool? snapshot, HttpContext http, OperationsAnalyticsReportService reports, CancellationToken ct) =>
            Results.Ok(await reports.ReadAsync(id, UserId(http), ct, snapshot ?? false))).AddEndpointFilter(RequireArchiveForCurrentScope);
        api.MapDelete("/reports/{id}", async (string id, HttpContext http, OperationsAnalyticsHistoryService history, CancellationToken ct) =>
        {
            await history.DeleteAsync(id, UserId(http), ct);
            return Results.NoContent();
        });
        var report = api.MapGroup("/reports/{id}").AddEndpointFilter(RequireArchiveForCurrentScope);
        report.MapGet("/combinations", async (string id, int? page, bool? snapshot, HttpContext http,
            OperationsAnalyticsReportService reports, CancellationToken ct) =>
            Results.Ok(await reports.CombinationsAsync(id, UserId(http), page ?? 1, ct, snapshot ?? false)));
        report.MapGet("/guards", async (string id, int? page, bool? snapshot, HttpContext http,
            OperationsAnalyticsReportService reports, CancellationToken ct) =>
            Results.Ok(await reports.GuardsAsync(id, UserId(http), page ?? 1, ct, snapshot ?? false)))
            .RequireAuthorization(UserPermissionNames.VIEW_ARCHIVE_SNAPSHOTS);
        report.MapGet("/users", async (string id, string? rankBy, int? page, int? maxRank, decimal? minRevenue,
            decimal? minRevenueShare, long? minInteractions, string? roomId, bool? snapshot, HttpContext http,
            OperationsAnalyticsRankingService rankings, CancellationToken ct) =>
            Results.Ok(await rankings.ReadAsync(id, UserId(http), new()
            {
                RankBy = rankBy ?? OperationsAnalyticsRankingQuery.REVENUE,
                Page = page ?? 1,
                MaxRank = maxRank,
                MinRevenue = minRevenue,
                MinRevenueShare = minRevenueShare,
                MinInteractions = minInteractions,
                RoomId = roomId
            }, ct, snapshot ?? false)));
        report.MapPost("/users/lookup", async (string id, OperationsAnalyticsUserLookup lookup, bool? snapshot, HttpContext http,
            OperationsAnalyticsReportService reports, CancellationToken ct) =>
        {
            var user = await reports.LookupAsync(id, UserId(http), lookup.Uid, ct, snapshot ?? false);
            if (user is not null && (!UserPermissionNames.IsGranted(http.User, UserPermissionNames.VIEW_ARCHIVE_SNAPSHOTS) ||
                !UserPermissionNames.IsGranted(http.User, UserPermissionNames.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE)))
            {
                user = user with { GuardMemberships = [] };
            }
            return user is null ? Results.NoContent() : Results.Ok(user);
        });
        report.MapPost("/multi-room-shares", async (string id, OperationsAnalyticsMultiRoomSharesQuery query, bool? snapshot,
            HttpContext http, OperationsAnalyticsRankingService rankings, CancellationToken ct) =>
            Results.Ok(await rankings.ReadMultiRoomSharesAsync(id, UserId(http), query, ct, snapshot ?? false)));
        return endpoints;
    }

    internal static ValueTask<object?> RequireArchiveForCurrentScope(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        if (!UserPermissionNames.IsGranted(http.User, UserPermissionNames.VIEW_LIVE_ARCHIVES) &&
            !(bool.TryParse(http.Request.Query["snapshot"], out var snapshot) && snapshot))
        {
            throw new InfrastructureException(MessageCode.REQUEST_FORBIDDEN, 403);
        }
        return next(invocation);
    }

    private static string UserId(HttpContext http) => http.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
}
