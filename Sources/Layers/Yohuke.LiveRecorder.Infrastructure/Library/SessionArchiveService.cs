using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Library;

/// <summary>读取与媒体保留状态独立的直播场次和事件范围。</summary>
public sealed class SessionArchiveService(IMongoContext context, TimeProvider timeProvider)
{
    private static FilterDefinitionBuilder<BroadcastSession> Filters => Builders<BroadcastSession>.Filter;
    private IMongoCollection<BroadcastSession> Sessions => context.Collection<BroadcastSession>("sessions");

    internal static FilterDefinition<BroadcastSession> Visible => Filters.Where(session =>
        !session.IsTrashed && !session.IsHidden && session.ProjectionReady && session.ArchiveState != SessionArchiveState.Purged &&
        session.ArchiveState != SessionArchiveState.InTrash);

    internal static FilterDefinition<BroadcastSession> Captured => Visible &
        (Filters.In(session => session.ArchiveState, new[] { SessionArchiveState.Available, SessionArchiveState.Missing }) |
         Filters.Where(session => session.HasDanmu) &
         (Filters.Eq(session => session.ArchiveState, SessionArchiveState.Legacy) | Filters.Exists(session => session.ArchiveState, false)));

    /// <summary>按直播间与 UTC 半开区间反向翻阅可用档案。</summary>
    public async Task<IReadOnlyList<BroadcastSession>> ListAsync(string? streamerId, long? roomId, DateTime? fromUtc, DateTime? toUtc,
        string? before, int? take, CancellationToken cancellationToken = default, string? search = null)
    {
        if (roomId <= 0 || (fromUtc is not null && toUtc <= fromUtc))
        {
            throw new InfrastructureException(MessageCode.LIBRARY_EVENT_RANGE_INVALID);
        }

        var filter = Captured;
        if (!string.IsNullOrEmpty(streamerId))
        {
            filter &= Filters.Eq(session => session.StreamerId, streamerId);
        }
        if (roomId is { } room)
        {
            filter &= Filters.Eq(session => session.RoomId, room);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            filter &= Filters.Regex(session => session.Title, new BsonRegularExpression(Regex.Escape(search[..Math.Min(search.Length, 200)]), "i"));
        }
        if (fromUtc is { } start)
        {
            filter &= Filters.Where(session => session.EndedAtUtc == null || session.EndedAtUtc > start);
        }
        if (toUtc is { } end)
        {
            filter &= Filters.Lt(session => session.StartedAtUtc, end);
        }
        if (!string.IsNullOrEmpty(before))
        {
            var previous = await Sessions.Find(session => session.Id == before).Project(session => new { session.StartedAtUtc, session.Id })
                .FirstOrDefaultAsync(cancellationToken) ?? throw new InfrastructureException(MessageCode.LIBRARY_CURSOR_NOT_FOUND);
            filter &= Filters.Lt(session => session.StartedAtUtc, previous.StartedAtUtc) |
                      (Filters.Eq(session => session.StartedAtUtc, previous.StartedAtUtc) & Filters.Lt(session => session.Id, previous.Id));
        }

        return await Sessions.Find(filter).SortByDescending(session => session.StartedAtUtc).ThenByDescending(session => session.Id)
            .Limit(Math.Clamp(take ?? 50, 1, 200)).ToListAsync(cancellationToken);
    }

    /// <summary>读取含历史档案或仍在监控的主播。</summary>
    public async Task<IReadOnlyList<Streamer>> GetStreamersAsync(CancellationToken cancellationToken = default)
    {
        using var cursor = await Sessions.DistinctAsync(session => session.StreamerId, Captured, cancellationToken: cancellationToken);
        var streamerIds = (await cursor.ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        using var platform = await context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION)
            .DistinctAsync(item => item.StreamerId, Builders<PlatformCollectionJob>.Filter.Eq(item => item.State, "Completed"),
                cancellationToken: cancellationToken);
        streamerIds.UnionWith(await platform.ToListAsync(cancellationToken));
        using var guards = await context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION)
            .DistinctAsync(item => item.StreamerId, Builders<AudienceGuardSnapshot>.Filter.Eq(item => item.State, "Published"),
                cancellationToken: cancellationToken);
        streamerIds.UnionWith(await guards.ToListAsync(cancellationToken));
        var builder = Builders<Streamer>.Filter;
        var filter = builder.Ne(streamer => streamer.IsMonitored, false) | builder.Eq(streamer => streamer.DataCollectionEnabled, true) |
                     builder.In(streamer => streamer.Id, streamerIds);
        return await context.Collection<Streamer>("streamers").Find(filter).SortBy(streamer => streamer.Name).ToListAsync(cancellationToken);
    }

    /// <summary>解析当前可访问的档案。</summary>
    public async Task<BroadcastSession> GetAsync(string id, CancellationToken cancellationToken = default) =>
        await Sessions.Find(Captured & Filters.Eq(session => session.Id, id)).FirstOrDefaultAsync(cancellationToken) ?? throw Missing();

    /// <summary>按完整直播档案的边界计算浏览时长。</summary>
    public double GetDuration(BroadcastSession session) => session.ArchiveDurationMs ?? Elapsed(session, timeProvider.GetUtcNow().UtcDateTime);

    /// <summary>按已发布分析的时间范围和覆盖信息读取场次。</summary>
    public async Task<SessionDetail> GetAnalysisAsync(string id, CancellationToken cancellationToken = default)
    {
        var session = await Sessions.Find(Visible & Filters.Eq(value => value.Id, id)).FirstOrDefaultAsync(cancellationToken) ?? throw Missing();
        return await GetAnalysisAsync(session, cancellationToken);
    }

    /// <summary>解析已授权场次的分析时间范围。</summary>
    public async Task<SessionDetail> GetAnalysisAsync(BroadcastSession session, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (!UsesMediaTimeline(session))
        {
            return BuildAnalysis(session, [], now);
        }

        var segments = await context.Collection<RecordingSegment>("segments")
            .Find(value => value.SessionId == session.Id && value.Revision == session.MediaRevision).ToListAsync(cancellationToken);
        return BuildAnalysis(session, segments, now);
    }

    internal static SessionDetail BuildAnalysis(BroadcastSession session, IEnumerable<RecordingSegment> segments, DateTime nowUtc)
    {
        if (!UsesMediaTimeline(session) && session.ArchiveAnalysisDurationMs is { } duration)
        {
            return new()
            {
                Session = session,
                DurationMs = duration,
                Gaps = session.ArchiveAnalysisGaps?.Select(gap => new TimelineGap { StartMs = gap.StartMs, EndMs = gap.EndMs }).ToList() ?? []
            };
        }
        if (session.MediaState == SessionMediaState.None)
        {
            return new() { Session = session, DurationMs = session.ArchiveDurationMs ?? Elapsed(session, nowUtc) };
        }
        return SessionTimeline.Build(session, segments, nowUtc);
    }

    internal static bool UsesMediaTimeline(BroadcastSession session) =>
        !(session.Lifecycle?.SupportsIndependentCapture == true && session.ArchiveState == SessionArchiveState.Available
            && session.ArchiveAnalysisDurationMs.HasValue) && (session.MediaState == SessionMediaState.Available ||
            session.MediaState != SessionMediaState.None && !session.ArchiveAnalysisDurationMs.HasValue);

    private static double Elapsed(BroadcastSession session, DateTime nowUtc) =>
        Math.Max(0, ((session.EndedAtUtc ?? nowUtc) - session.StartedAtUtc).TotalMilliseconds);

    private static InfrastructureException Missing() => new(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
}
