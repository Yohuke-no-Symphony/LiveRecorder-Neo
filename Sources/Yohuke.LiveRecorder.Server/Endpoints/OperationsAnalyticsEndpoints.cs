using System.Security.Claims;
using System.Globalization;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.Auth;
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
            .RequireAuthorization(UserPermissionNames.VIEW_RECORDINGS, UserPermissionNames.VIEW_OPERATIONS_ANALYTICS);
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
        api.MapGet("/reports", async (int? page, string? type, HttpContext http, OperationsAnalyticsHistoryService history, CancellationToken ct) =>
            Results.Ok(await history.ListAsync(UserId(http), page ?? 1, ct, type)));
        api.MapPost("/reports", async (OperationsAnalyticsQuery query, HttpContext http, OperationsAnalyticsReportService reports, CancellationToken ct) =>
        {
            var status = await reports.CreateAsync(query, UserId(http), http.User.Identity?.Name ?? "", ct);
            return Results.Accepted($"/api/operations-analytics/reports/{status.Id}", status);
        });
        api.MapGet("/reports/{id}", async (string id, bool? snapshot, HttpContext http, OperationsAnalyticsReportService reports, CancellationToken ct) =>
            Results.Ok(await reports.ReadAsync(id, UserId(http), ct, snapshot ?? false)));
        api.MapDelete("/reports/{id}", async (string id, HttpContext http, OperationsAnalyticsHistoryService history, CancellationToken ct) =>
        {
            await history.DeleteAsync(id, UserId(http), ct);
            return Results.NoContent();
        });
        api.MapGet("/reports/{id}/combinations", async (string id, int? page, bool? snapshot, HttpContext http,
            OperationsAnalyticsReportService reports, CancellationToken ct) =>
            Results.Ok(await reports.CombinationsAsync(id, UserId(http), page ?? 1, ct, snapshot ?? false)));
        api.MapGet("/reports/{id}/users", async (string id, string? rankBy, int? page, int? maxRank, decimal? minRevenue,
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
        api.MapPost("/reports/{id}/users/lookup", async (string id, OperationsAnalyticsUserLookup lookup, bool? snapshot, HttpContext http,
            OperationsAnalyticsReportService reports, CancellationToken ct) =>
        {
            var user = await reports.LookupAsync(id, UserId(http), lookup.Uid, ct, snapshot ?? false);
            return user is null ? Results.NoContent() : Results.Ok(user);
        });
        api.MapPost("/reports/{id}/multi-room-shares", async (string id, OperationsAnalyticsMultiRoomSharesQuery query, bool? snapshot,
            HttpContext http, OperationsAnalyticsRankingService rankings, CancellationToken ct) =>
            Results.Ok(await rankings.ReadMultiRoomSharesAsync(id, UserId(http), query, ct, snapshot ?? false)));
        var ai = api.MapGroup("/reports/{id}/ai");
        ai.MapQuestions();
        ai.MapPost("", async (string id, OperationsAudiencePreferencesRequest request, HttpContext http,
            OperationsAudiencePreferencesService preferences, CancellationToken ct) =>
        {
            var result = await preferences.CreateAsync(id, UserId(http), http.User.Identity?.Name ?? "", request.Uid,
                CultureInfo.CurrentUICulture.Name, request.Force, ct);
            return Results.Accepted($"/api/operations-analytics/reports/{id}/ai/{result.Job!.Id}", result);
        }).RequireAuthorization(UserPermissionNames.GENERATE_ANALYTICS);
        ai.MapPost("/status", async (string id, OperationsAudiencePreferencesRequest request, bool? snapshot, HttpContext http,
            OperationsAudiencePreferencesService preferences, CancellationToken ct) =>
            Results.Ok(await preferences.LatestAsync(id, UserId(http), request.Uid, ct, snapshot ?? false)));
        ai.MapGet("/{jobId}", async (string id, string jobId, bool? snapshot, HttpContext http,
            OperationsAudiencePreferencesService preferences, CancellationToken ct) =>
            Results.Ok(await preferences.ReadAsync(id, UserId(http), jobId, ct, snapshot ?? false)));
        ai.MapPost("/{jobId}/cancel", async (string id, string jobId, HttpContext http,
            OperationsAudiencePreferencesService preferences, CancellationToken ct) =>
        {
            await preferences.CancelAsync(id, UserId(http), jobId, ct);
            return Results.NoContent();
        }).RequireAuthorization(UserPermissionNames.GENERATE_ANALYTICS);
        return endpoints;
    }

    private static string UserId(HttpContext http) => http.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
}
