using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Library;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.DataCollection;

/// <summary>按本地日历汇总主播已归档的场次和已发布的平台观测。</summary>
public sealed class StreamerArchiveOverviewService(IMongoContext context, ISettingsStore settings,
    PlatformArchiveService archives, TimeProvider clock)
{
    /// <summary>读取各权限允许返回的总览区块。</summary>
    public async Task<StreamerArchiveOverview> ReadAsync(string streamerId, int? days, string? timeZone, bool viewLive,
        bool viewPlatform, CancellationToken ct)
    {
        if (!viewLive && !viewPlatform)
        {
            throw new InfrastructureException(MessageCode.REQUEST_FORBIDDEN, 403);
        }
        var length = days ?? 7;
        if (length is not (7 or 30 or 90) || streamerId.Length is 0 or > 128)
        {
            throw Invalid();
        }
        var zoneId = timeZone ?? (await settings.GetAsync(ct)).TimeZone;
        if (zoneId.Length is 0 or > 128 || timeZone is not null && zoneId != "UTC" && !TimeZoneInfo.TryConvertIanaIdToWindowsId(zoneId, out _) ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone))
        {
            throw Invalid();
        }

        var streamer = await context.Collection<Streamer>("streamers").Find(item => item.Id == streamerId)
            .Project(item => new Streamer { Id = item.Id, RoomId = item.RoomId, Uid = item.Uid }).FirstOrDefaultAsync(ct)
            ?? throw new InfrastructureException(MessageCode.REQUEST_ENDPOINT_NOT_FOUND, 404);
        var now = clock.GetUtcNow().UtcDateTime;
        var endDate = DaysDate(now, zone);
        var startDate = endDate.AddDays(1 - length);
        var dates = Enumerable.Range(0, length).Select(startDate.AddDays).ToArray();
        var bounds = dates.Select(date => OperationsAnalyticsCalendar.StartOfDayUtc(date, zone, 0)).Append(now).ToArray();

        var live = viewLive ? await ReadLiveAsync(streamer.Id, dates, bounds, zone, ct) : null;
        var platform = viewPlatform ? await ReadPlatformAsync(streamer, dates, bounds, zone, ct) : null;
        return new(length, zoneId, startDate, endDate, bounds[0], now, live, platform);
    }

    private async Task<StreamerArchiveLiveOverview> ReadLiveAsync(string streamerId, DateOnly[] dates, DateTime[] bounds,
        TimeZoneInfo zone, CancellationToken ct)
    {
        var from = bounds[0];
        var to = bounds[^1];
        var scope = SessionArchiveService.Captured & Builders<BroadcastSession>.Filter.Where(item => item.StreamerId == streamerId &&
            item.StartedAtUtc < to && (item.EndedAtUtc == null || item.EndedAtUtc > from));
        var sessionCounts = new long[dates.Length];
        var durations = new double[dates.Length];
        using var cursor = await context.Collection<BroadcastSession>("sessions").Find(scope)
            .Project(item => new { item.StartedAtUtc, item.EndedAtUtc }).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var session in cursor.Current)
            {
                var start = session.StartedAtUtc;
                var end = session.EndedAtUtc is { } closed && closed < to ? closed : to;
                var index = Math.Max(0, DaysDate(start, zone).DayNumber - dates[0].DayNumber);
                if (start >= from)
                {
                    sessionCounts[index]++;
                }
                for (; index < dates.Length && bounds[index] < end; index++)
                {
                    var left = start > bounds[index] ? start : bounds[index];
                    var right = end < bounds[index + 1] ? end : bounds[index + 1];
                    durations[index] += Math.Max(0, (right - left).TotalMilliseconds);
                }
            }
        }

        var daily = dates.Select((date, index) => new StreamerArchiveLiveDay(date, sessionCounts[index], durations[index])).ToArray();
        return new(sessionCounts.Sum(), durations.Sum(), daily);
    }

    private async Task<StreamerArchivePlatformOverview> ReadPlatformAsync(Streamer streamer, DateOnly[] dates, DateTime[] bounds,
        TimeZoneInfo zone, CancellationToken ct)
    {
        var from = bounds[0];
        var to = bounds[^1];
        var followers = context.Collection<PlatformFollowerSnapshot>(PlatformFollowerSnapshot.COLLECTION)
            .Find(item => item.StreamerId == streamer.Id && item.Status == "Complete" && item.Followers != null &&
                          item.CreatedAtUtc <= to && item.ObservedAtUtc >= from && item.ObservedAtUtc < to)
            .SortBy(item => item.ObservedAtUtc).ThenBy(item => item.Id)
            .Project(item => new { item.ObservedAtUtc, Value = item.Followers!.Value }).ToListAsync(ct);
        var guards = context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION)
            .Find(PlatformArchiveService.GuardScope(streamer) & Builders<AudienceGuardSnapshot>.Filter.Where(item =>
                item.PublishedAtUtc <= to && item.FinishedAtUtc >= from && item.FinishedAtUtc < to))
            .SortBy(item => item.FinishedAtUtc).ThenBy(item => item.Id)
            .Project(item => new { ObservedAtUtc = item.FinishedAtUtc!.Value, item.MemberCount, item.ExpectedCount }).ToListAsync(ct);
        var medals = archives.ReadDailyMedalsAsync(streamer, from, to, zone, ct);
        var videos = ReadVideosAsync(streamer.Id, dates, bounds, zone, ct);
        await Task.WhenAll(followers, guards, medals, videos);
        var followerRows = await followers;
        var guardRows = await guards;
        var medalRows = await medals;
        var videoStats = await videos;

        var followerDays = followerRows.GroupBy(item => DaysDate(item.ObservedAtUtc, zone)).ToDictionary(group => group.Key, group => group.Last().Value);
        var guardDays = guardRows.GroupBy(item => DaysDate(item.ObservedAtUtc, zone)).ToDictionary(group => group.Key, group => group.Last().MemberCount);
        var medalDays = medalRows.Select(item => new StreamerArchiveMedalOverview(item.ObservedAtUtc,
            (int)item.Metrics["audience"]!.Value, (long)item.Metrics["covered"]!.Value, (long)item.Metrics["medalHolders"]!.Value, item.Coverage))
            .ToDictionary(item => DaysDate(item.ObservedAtUtc, zone));
        var daily = dates.Select((date, index) =>
        {
            var medal = medalDays.GetValueOrDefault(date);
            return new StreamerArchivePlatformDay(date, followerDays.TryGetValue(date, out var follower) ? follower : null,
                medal?.Audience, medal?.Covered, medal?.MedalHolders, guardDays.TryGetValue(date, out var guard) ? guard : null,
                videoStats.DailyCounts[index]);
        }).ToArray();

        var latestFollower = followerRows.LastOrDefault();
        var latestGuard = guardRows.LastOrDefault();
        return new(latestFollower is null ? null : new(latestFollower.ObservedAtUtc, latestFollower.Value,
                followerRows.Count > 1 ? latestFollower.Value - followerRows[0].Value : null, followerRows.Count),
            medalDays.Values.MaxBy(item => item.ObservedAtUtc),
            latestGuard is null ? null : new(latestGuard.ObservedAtUtc, latestGuard.MemberCount, latestGuard.ExpectedCount,
                latestGuard.ExpectedCount is > 0 ? (decimal)latestGuard.MemberCount / latestGuard.ExpectedCount.Value : null),
            videoStats.Overview, daily);
    }

    private async Task<(StreamerArchiveVideoOverview Overview, long?[] DailyCounts)> ReadVideosAsync(string streamerId,
        DateOnly[] dates, DateTime[] bounds, TimeZoneInfo zone, CancellationToken ct)
    {
        var from = bounds[0];
        var to = bounds[^1];
        var jobs = context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var published = PlatformCollectionService.PublishedDirectories(streamerId, to);
        var latest = await jobs.Find(published).SortByDescending(item => item.ObservedAtUtc).ThenByDescending(item => item.Id)
            .Project(item => new { item.ObservedAtUtc, item.FinishedAtUtc, item.VideoFromUtc }).FirstOrDefaultAsync(ct);
        var daily = new long?[dates.Length];
        if (latest is null)
        {
            return (new(null, null, null, false, false), daily);
        }

        var directories = await jobs.Find(published & Builders<PlatformCollectionJob>.Filter.Where(item => item.FinishedAtUtc >= from))
            .Project(item => new { item.Id, item.VideoFromUtc, item.ObservedAtUtc, item.FinishedAtUtc }).ToListAsync(ct);
        var ids = directories.Select(item => item.Id).ToArray();
        var coverage = CombineCoverage(directories.Select(item => (item.VideoFromUtc ?? DateTime.MinValue,
            item.ObservedAtUtc ?? item.FinishedAtUtc!.Value)));
        if (ids.Length > 0)
        {
            var filter = Builders<PlatformVideo>.Filter;
            var videos = await context.Collection<PlatformVideo>(PlatformVideo.COLLECTION).Aggregate()
                .Match(filter.Where(item => item.StreamerId == streamerId && item.PublishedAtUtc >= from && item.PublishedAtUtc < to &&
                                           item.ObservedAtUtc <= to) &
                       filter.In(item => item.DirectoryJobId, ids))
                .Group(item => item.Bvid, group => new { PublishedAtUtc = group.Min(item => item.PublishedAtUtc) }).ToListAsync(ct);
            foreach (var video in videos)
            {
                var index = DaysDate(video.PublishedAtUtc, zone).DayNumber - dates[0].DayNumber;
                daily[index] = daily[index].GetValueOrDefault() + 1;
            }
        }
        for (var i = 0; i < daily.Length; i++)
        {
            if (daily[i] is null && coverage.Any(span => span.From <= bounds[i] && span.To >= bounds[i + 1]))
            {
                daily[i] = 0;
            }
        }
        var covered = coverage.Any(span => span.From <= from && span.To >= to);
        var total = daily.Sum();
        return (new(total > 0 || covered ? total : null, latest.ObservedAtUtc ?? latest.FinishedAtUtc, latest.VideoFromUtc, true, covered), daily);
    }

    private static IReadOnlyList<(DateTime From, DateTime To)> CombineCoverage(IEnumerable<(DateTime From, DateTime To)> periods)
    {
        var merged = new List<(DateTime From, DateTime To)>();
        foreach (var period in periods.Where(item => item.To > item.From).OrderBy(item => item.From))
        {
            if (merged.Count == 0 || period.From > merged[^1].To)
            {
                merged.Add(period);
            }
            else if (period.To > merged[^1].To)
            {
                merged[^1] = (merged[^1].From, period.To);
            }
        }
        return merged;
    }

    private static DateOnly DaysDate(DateTime utc, TimeZoneInfo zone) => OperationsAnalyticsCalendar.GetOperatingDate(utc, zone, 0);
    private static InfrastructureException Invalid() => new(MessageCode.REQUEST_INVALID);
}
