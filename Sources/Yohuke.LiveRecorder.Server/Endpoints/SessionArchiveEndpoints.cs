using System.Security.Claims;
using System.Text.RegularExpressions;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Library;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Playback;
using Yohuke.LiveRecorder.Infrastructure.Storage;
using Yohuke.LiveRecorder.Server.Contracts;
using Yohuke.LiveRecorder.Server.Localization;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>按档案权限交付直播数据及单场统计。</summary>
public static class SessionArchiveEndpoints
{
    /// <summary>注册档案浏览、导出和永久清理接口。</summary>
    public static IEndpointRouteBuilder MapSessionArchiveEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api/live-archives").RequireAuthorization();
        api.AddEndpointFilter((invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(invocation);
        });
        api.MapGet("/streamers", async (SessionArchiveService archives, CancellationToken ct) =>
            Results.Ok((await archives.GetStreamersAsync(ct)).Select(streamer => new
            {
                streamer.Id, streamer.RoomId, streamer.Uid, streamer.Name, streamer.AvatarUrl, streamer.IsLive
            })))
            .RequireAuthorization(UserPermissionNames.VIEW_LIVE_ARCHIVES);
        var viewing = api.MapGroup("").RequireAuthorization(UserPermissionNames.VIEW_LIVE_ARCHIVES);
        viewing.MapGet("", async (string? streamerId, long? roomId, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, string? before,
            int? take, string? search, SessionArchiveService archives, CancellationToken ct) =>
        {
            var sessions = await archives.ListAsync(streamerId, roomId, fromUtc?.UtcDateTime, toUtc?.UtcDateTime, before, take, ct, search);
            return Results.Ok(sessions.Select(session => new SessionArchiveResponse(session, archives.GetDuration(session))));
        });
        viewing.MapGet("/{id}/cover", async (string id, SessionCoverService covers, CancellationToken ct) =>
        {
            var path = await covers.GetArchiveAsync(id, ct);
            return path is null ? Results.NotFound() : LibraryEndpoints.SavedImage(path);
        });
        viewing.MapGet("/{id}", async (string id, SessionArchiveService archives, CancellationToken ct) =>
        {
            var session = await archives.GetAsync(id, ct);
            var detail = await archives.GetAnalysisAsync(session, ct);
            return Results.Ok(new SessionArchiveResponse(session, archives.GetDuration(session), detail.DurationMs));
        });
        viewing.MapGet("/{id}/events", async (string id, double? fromMs, double? toMs, string? kind, long? cursor, int? limit,
            bool? translationsOnly, SessionArchiveService archives, IAppPaths paths, SessionEventReader reader,
            ISettingsStore settingsStore, CancellationToken ct) =>
        {
            var session = await archives.GetAsync(id, ct);
            var duration = archives.GetDuration(session);
            RequireEventSource(session);
            var from = fromMs ?? 0;
            var until = toMs ?? duration;
            if (!double.IsFinite(from) || !double.IsFinite(until) || from < 0 || until < from)
            {
                throw new InfrastructureException(MessageCode.LIBRARY_EVENT_RANGE_INVALID);
            }
            var pattern = translationsOnly == true
                ? TranslationDanmuPattern.Create(TranslationDanmuPattern.Resolve(session, await settingsStore.GetAsync(ct)))
                : null;
            try
            {
                var result = from >= duration || until <= from ? new EventPage() : await reader.ReadAsync(session, paths.RecordsDirectory, from,
                    Math.BitDecrement(Math.Min(until, duration)), translationsOnly == true ? "Danmu" : kind, cursor, limit ?? 300, pattern, ct);
                return Results.Ok(LocalizedState.ForResponse(result));
            }
            catch (RegexMatchTimeoutException)
            {
                throw new InfrastructureException(MessageCode.TRANSLATION_DANMU_PATTERN_TIMEOUT);
            }
        });
        viewing.MapGet("/{id}/events/download", DownloadEventsAsync);
        viewing.MapGet("/{id}/timeline", ReadTimelineAsync);
        var analysis = viewing.MapGroup("/{id}/analytics").RequireAuthorization(UserPermissionNames.VIEW_ANALYTICS);
        analysis.MapGet("", ReadAnalyticsAsync);
        analysis.MapGet("/contributions", ReadContributionsAsync);
        var managing = viewing.MapGroup("").RequireAuthorization(UserPermissionNames.PURGE_LIVE_ARCHIVES);
        managing.MapDelete("/{id}", async (string id, HttpContext http, SessionArchiveTrashService trash, CancellationToken ct) =>
        {
            await trash.TrashAsync(id, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct);
            return Results.NoContent();
        });
        managing.MapPost("/trash", TrashBatchAsync);
        return endpoints;
    }

    private static async Task<IResult> TrashBatchAsync(SessionTrashRequest request, HttpContext http, SessionArchiveTrashService trash,
        CancellationToken ct)
    {
        if (request.SessionIds is null || request.SessionIds.Count is < 1 or > 200 || request.SessionIds.Any(string.IsNullOrWhiteSpace))
        {
            throw new InfrastructureException(MessageCode.LIBRARY_DELETE_COUNT_INVALID);
        }
        var ownerId = http.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var results = new List<SessionTrashResult>();
        foreach (var id in request.SessionIds.Distinct(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await trash.TrashAsync(id, ownerId, ct);
                results.Add(new() { SessionId = id, Success = true });
            }
            catch (InfrastructureException error)
            {
                results.Add(new() { SessionId = id, Error = LocalizedText.Format(error.Code, error.Message, error.Arguments) });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                results.Add(new() { SessionId = id, Error = LocalizedText.Get(MessageCode.LIBRARY_DELETE_FILES_FAILED) });
            }
        }
        return Results.Ok(results);
    }

    internal static async Task<IResult> DownloadEventsAsync(string id, bool? translationsOnly, HttpContext http,
        SessionArchiveService archives, IAppPaths paths, ISettingsStore settingsStore, SessionEventExportService exporter, CancellationToken ct)
    {
        var session = await archives.GetAsync(id, ct);
        RequireEventSource(session);
        var pattern = translationsOnly == true
            ? TranslationDanmuPattern.Create(TranslationDanmuPattern.Resolve(session, await settingsStore.GetAsync(ct)))
            : null;
        try
        {
            var (content, fileName) = await exporter.ExportAsync(session, paths.RecordsDirectory, pattern, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(content, "text/plain; charset=utf-8", fileName);
        }
        catch (RegexMatchTimeoutException)
        {
            throw new InfrastructureException(MessageCode.TRANSLATION_DANMU_PATTERN_TIMEOUT);
        }
    }

    private static void RequireEventSource(BroadcastSession session)
    {
        if (session.ArchiveState == SessionArchiveState.Missing)
        {
            throw new InfrastructureException(MessageCode.LIBRARY_ARCHIVE_SOURCE_MISSING, StatusCodes.Status404NotFound);
        }
    }

    internal static async Task<IResult> ReadTimelineAsync(string id, int? bucketCount, SessionArchiveService archives, IAppPaths paths,
        SessionTimelineService timeline, CancellationToken ct)
    {
        var detail = await archives.GetAnalysisAsync(id, ct);
        return Results.Ok(await timeline.GetAsync(detail.Session, paths.RecordsDirectory, detail.DurationMs, bucketCount ?? 300, ct));
    }

    internal static async Task<IResult> ReadContributionsAsync(string id, string kind, string? view, double? fromMs, double? toMs,
        int? cursor, int? limit, string? snapshotId, SessionArchiveService archives, IAppPaths paths, AnalyticsContributionService contributions,
        CancellationToken ct)
    {
        var detail = await archives.GetAnalysisAsync(id, ct);
        return Results.Ok(await contributions.GetAsync(detail, paths.RecordsDirectory, kind, view ?? "events", fromMs, toMs, cursor ?? 0, limit ?? 50, snapshotId, ct));
    }

    internal static async Task<IResult> ReadAnalyticsAsync(string id, double? fromMs, double? toMs, SessionArchiveService archives,
        IAppPaths paths, AnalyticsService analytics, ISettingsStore settingsStore, CancellationToken ct)
    {
        var detail = await archives.GetAnalysisAsync(id, ct);
        if (fromMs is { } from && (!double.IsFinite(from) || from < 0 || from >= detail.DurationMs)
            || toMs is { } to && (!double.IsFinite(to) || to <= (fromMs ?? 0) || to > detail.DurationMs))
        {
            throw new InfrastructureException(MessageCode.LIBRARY_EVENT_RANGE_INVALID);
        }
        var pattern = TranslationDanmuPattern.Resolve(detail.Session, await settingsStore.GetAsync(ct));
        try
        {
            var report = await analytics.GetAsync(detail.Session, paths.RecordsDirectory, detail.DurationMs, pattern, fromMs, toMs, ct);
            report.CoverageGaps = Math.Max(report.CoverageGaps, detail.Gaps.Count(gap => gap.StartMs < (toMs ?? detail.DurationMs) && gap.EndMs > (fromMs ?? 0)));
            return Results.Ok(report);
        }
        catch (RegexMatchTimeoutException)
        {
            throw new InfrastructureException(MessageCode.TRANSLATION_DANMU_PATTERN_TIMEOUT);
        }
    }
}
