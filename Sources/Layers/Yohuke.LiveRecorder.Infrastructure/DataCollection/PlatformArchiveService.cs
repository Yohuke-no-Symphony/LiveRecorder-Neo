using System.Globalization;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.DataCollection;

/// <summary>读取并比较主播范围内已经发布的平台观测。</summary>
public sealed class PlatformArchiveService(IMongoContext context, AudienceMedalStore medalStore, PlatformCollectionService collection)
{
    private const int PAGE_SIZE = 30;

    /// <summary>按 UTC 观测区间分页读取指定类型的平台快照。</summary>
    public async Task<PlatformArchivePage<PlatformArchivePoint>> ReadAsync(string streamerId, string kind, string? bvid,
        DateTime? fromUtc, DateTime? toUtc, int page, DateTime asOfUtc, CancellationToken ct)
    {
        Validate(kind, bvid, fromUtc, toUtc, page);
        var streamer = await StreamerAsync(streamerId, ct);
        return await ReadCoreAsync(streamer, kind, bvid, fromUtc, toUtc, page, asOfUtc, null, ct);
    }

    /// <summary>比较同一对象的两次观测，保留缺失值和负向变化。</summary>
    public async Task<PlatformArchiveComparison> CompareAsync(string streamerId, string kind, string? bvid, string beforeId,
        string afterId, DateTime asOfUtc, CancellationToken ct)
    {
        Validate(kind, bvid, null, null, 1);
        if (beforeId == afterId || !IsId(beforeId) || !IsId(afterId))
        {
            throw Invalid();
        }
        var streamer = await StreamerAsync(streamerId, ct);
        var matches = await ReadCoreAsync(streamer, kind, bvid, null, null, 1, asOfUtc, [beforeId, afterId], ct);
        var before = matches.Items.FirstOrDefault(item => item.Id == beforeId) ?? throw Missing();
        var after = matches.Items.FirstOrDefault(item => item.Id == afterId) ?? throw Missing();
        if (before.ObservedAtUtc > after.ObservedAtUtc)
        {
            throw Invalid();
        }
        return new(before, after, Difference(before.Metrics, after.Metrics));
    }

    /// <summary>按标题或 BV 号筛选已发布的稿件目录，并返回采集状态。</summary>
    public async Task<PlatformArchiveVideos> VideosAsync(string streamerId, int page, DateTime asOfUtc, CancellationToken ct,
        bool showCurrentState = true, string? query = null, string? bvid = null)
    {
        EnsurePage(page);
        if (bvid is not null && !IsBvid(bvid))
        {
            throw Invalid();
        }
        await StreamerAsync(streamerId, ct);
        var directory = await collection.ReadPublishedDirectoryAsync(streamerId, ct, asOfUtc);
        var state = showCurrentState ? (await collection.ReadStatusAsync(streamerId, ct)).Kinds
            .FirstOrDefault(item => item.Kind == "VideoDirectory")?.State : null;
        if (directory is null || directory.FinishedAtUtc > asOfUtc)
        {
            return new([], page, PAGE_SIZE, 0, null, state ?? "Unavailable", null, null, null);
        }
        var videos = context.Collection<PlatformVideo>(PlatformVideo.COLLECTION);
        var filter = Builders<PlatformVideo>.Filter.Eq(item => item.DirectoryJobId, directory.Id) &
                     Builders<PlatformVideo>.Filter.Eq(item => item.StreamerId, streamerId);
        if (bvid is not null)
        {
            filter &= Builders<PlatformVideo>.Filter.Eq(item => item.Bvid, bvid);
        }
        if (!string.IsNullOrWhiteSpace(query))
        {
            var literal = Regex.Escape(query.Trim()).Replace("\0", "\\x00");
            filter &= Builders<PlatformVideo>.Filter.Regex(item => item.Title, new BsonRegularExpression(literal, "i"));
        }
        var records = await ReadPageAsync(videos, filter, Builders<PlatformVideo>.Sort
            .Descending(item => item.PublishedAtUtc).Ascending(item => item.Bvid), page, ct);
        var views = await LatestVideoViewsAsync(streamerId, directory.StreamerUid, records.Items, asOfUtc, ct);
        return new(records.Items.Select(item => new PlatformArchiveVideo(item.Bvid, item.Title, item.PublishedAtUtc,
            item.ObservedAtUtc, item.CoverUrl, item.DurationSeconds, views.GetValueOrDefault(item.Bvid)))
            .ToArray(), page, PAGE_SIZE, records.Total, records.NextPage, state ?? "Completed",
            directory.FinishedAtUtc, directory.VideoFromUtc, directory.DirectoryComplete);
    }

    private async Task<Dictionary<string, long?>> LatestVideoViewsAsync(string streamerId, string streamerUid,
        IReadOnlyList<PlatformVideo> videos, DateTime asOfUtc, CancellationToken ct)
    {
        if (videos.Count == 0)
        {
            return new(StringComparer.Ordinal);
        }

        var bvids = videos.Select(video => video.Bvid).ToArray();
        var statistics = context.Collection<PlatformVideoStatisticsSnapshot>(PlatformVideoStatisticsSnapshot.COLLECTION);
        var publication = new BsonDocument("$lookup", new BsonDocument
        {
            { "from", PlatformCollectionJob.COLLECTION }, { "localField", "_id" }, { "foreignField", "_id" },
            { "let", new BsonDocument("bvid", "$" + nameof(PlatformVideoStatisticsSnapshot.Bvid)) },
            { "pipeline", new BsonArray
                {
                    new BsonDocument("$match", new BsonDocument
                    {
                        { nameof(PlatformCollectionJob.StreamerId), streamerId }, { nameof(PlatformCollectionJob.StreamerUid), streamerUid },
                        { nameof(PlatformCollectionJob.Kind), PlatformCollectionAssignment.VIDEO_STATISTICS },
                        { nameof(PlatformCollectionJob.State), "Completed" }, { nameof(PlatformCollectionJob.IsActive), false },
                        { nameof(PlatformCollectionJob.FinishedAtUtc), new BsonDocument("$lte", asOfUtc) },
                        { "$expr", new BsonDocument("$eq", new BsonArray { "$" + nameof(PlatformCollectionJob.Bvid), "$$bvid" }) }
                    }),
                    new BsonDocument("$project", new BsonDocument("_id", 1))
                }
            },
            { "as", "PublishedJob" }
        });
        var rows = await statistics.Aggregate().Match(Builders<PlatformVideoStatisticsSnapshot>.Filter
                .In(item => item.Bvid, bvids) & Builders<PlatformVideoStatisticsSnapshot>.Filter.Where(item =>
                    item.StreamerId == streamerId && item.StreamerUid == streamerUid && item.Status == "Complete" &&
                    item.Views >= 0 && item.ObservedAtUtc <= asOfUtc && item.CreatedAtUtc <= asOfUtc))
            .SortByDescending(item => item.ObservedAtUtc).ThenByDescending(item => item.Id)
            .AppendStage<BsonDocument>(publication)
            .AppendStage<BsonDocument>(new BsonDocument("$match", new BsonDocument("PublishedJob.0", new BsonDocument("$exists", true))))
            .AppendStage<BsonDocument>(new BsonDocument("$group", new BsonDocument
            {
                { "_id", "$" + nameof(PlatformVideoStatisticsSnapshot.Bvid) },
                { "Views", new BsonDocument("$first", "$" + nameof(PlatformVideoStatisticsSnapshot.Views)) }
            })).ToListAsync(ct);
        return rows.ToDictionary(row => row["_id"].AsString, row => (long?)row["Views"].ToInt64(), StringComparer.Ordinal);
    }

    /// <summary>读取一份已发布的观众观测，调用端先校验观众明细权限。</summary>
    public async Task<PlatformArchivePage<PlatformArchiveAudience>> AudienceAsync(string streamerId, string kind, string snapshotId,
        int page, DateTime asOfUtc, CancellationToken ct)
    {
        EnsurePage(page);
        if (kind is not ("medals" or "guards") || !IsId(snapshotId))
        {
            throw Invalid();
        }
        var streamer = await StreamerAsync(streamerId, ct);
        if (kind == "guards")
        {
            var exists = await Guards.Find(GuardScope(streamer) & Builders<AudienceGuardSnapshot>.Filter.Where(item =>
                item.Id == snapshotId && item.PublishedAtUtc <= asOfUtc && item.FinishedAtUtc <= asOfUtc)).AnyAsync(ct);
            if (!exists)
            {
                throw Missing();
            }
            var rows = await ReadPageAsync(Members, Builders<AudienceGuardMember>.Filter.Eq(item => item.SnapshotId, snapshotId),
                Builders<AudienceGuardMember>.Sort.Ascending(item => item.Rank).Ascending(item => item.Uid), page, ct);
            return Map(rows, item => new PlatformArchiveAudience(item.Uid, item.GuardLevel, item.AccompanyDays,
                UserName: item.UserName, AvatarUrl: item.AvatarUrl));
        }

        var jobs = await MedalJobsAsync(streamerId, null, null, asOfUtc, 1, [snapshotId], ct);
        if (jobs.Total != 1)
        {
            throw Missing();
        }
        var medals = await ReadPageAsync(Medals, MedalScope(snapshotId, asOfUtc), Builders<AudienceMedalSnapshot>.Sort
            .Ascending(item => item.Id), page, ct);
        var observations = medals.Items.ToList();
        await medalStore.ResolveStatesAsync(observations, ct);
        var uid = streamer.Uid.ToString(CultureInfo.InvariantCulture);
        return new(observations.Select(item => new PlatformArchiveAudience(item.Uid,
            MedalLevel: item.Medals.FirstOrDefault(medal => medal.TargetUid == uid)?.Level)).ToArray(), page,
            PAGE_SIZE, medals.Total, medals.NextPage);
    }

    internal static IReadOnlyDictionary<string, decimal?> Difference(IReadOnlyDictionary<string, decimal?> before,
        IReadOnlyDictionary<string, decimal?> after) => before.Keys.Union(after.Keys, StringComparer.Ordinal)
        .ToDictionary(key => key, key => before.GetValueOrDefault(key) is { } earlier && after.GetValueOrDefault(key) is { } later
            ? (decimal?)(later - earlier) : null, StringComparer.Ordinal);

    private async Task<PlatformArchivePage<PlatformArchivePoint>> ReadCoreAsync(Streamer streamer, string kind, string? bvid,
        DateTime? from, DateTime? to, int page, DateTime asOf, string[]? ids, CancellationToken ct)
    {
        switch (kind)
        {
            case "followers":
            {
                var data = context.Collection<PlatformFollowerSnapshot>(PlatformFollowerSnapshot.COLLECTION);
                var filter = Builders<PlatformFollowerSnapshot>.Filter;
                var scope = filter.Where(item => item.StreamerId == streamer.Id && item.CreatedAtUtc <= asOf) &
                            TimeScope(filter, item => item.ObservedAtUtc, from, to, asOf);
                if (ids is not null)
                {
                    scope &= filter.In(item => item.Id, ids);
                }
                var rows = await ReadPageAsync(data, scope, Builders<PlatformFollowerSnapshot>.Sort
                    .Descending(item => item.ObservedAtUtc).Descending(item => item.Id), page, ct);
                return Map(rows, item => new PlatformArchivePoint(item.Id, item.ObservedAtUtc, item.Status,
                    new Dictionary<string, decimal?> { ["followers"] = item.Followers }));
            }
            case "videos":
            {
                var data = context.Collection<PlatformVideoStatisticsSnapshot>(PlatformVideoStatisticsSnapshot.COLLECTION);
                var filter = Builders<PlatformVideoStatisticsSnapshot>.Filter;
                var scope = filter.Where(item => item.StreamerId == streamer.Id && item.Bvid == bvid && item.CreatedAtUtc <= asOf) &
                            TimeScope(filter, item => item.ObservedAtUtc, from, to, asOf);
                if (ids is not null)
                {
                    scope &= filter.In(item => item.Id, ids);
                }
                var rows = await ReadPageAsync(data, scope, Builders<PlatformVideoStatisticsSnapshot>.Sort
                    .Descending(item => item.ObservedAtUtc).Descending(item => item.Id), page, ct);
                return Map(rows, item => new PlatformArchivePoint(item.Id, item.ObservedAtUtc, item.Status,
                    new Dictionary<string, decimal?> { ["views"] = item.Views, ["likes"] = item.Likes, ["coins"] = item.Coins,
                        ["favorites"] = item.Favorites, ["replies"] = item.Replies }));
            }
            case "guards":
            {
                var filter = Builders<AudienceGuardSnapshot>.Filter;
                var scope = GuardScope(streamer) & filter.Lte(item => item.PublishedAtUtc, asOf) &
                            TimeScope(filter, item => item.FinishedAtUtc, from, to, asOf);
                if (ids is not null)
                {
                    scope &= filter.In(item => item.Id, ids);
                }
                var rows = await ReadPageAsync(Guards, scope, Builders<AudienceGuardSnapshot>.Sort
                    .Descending(item => item.FinishedAtUtc).Descending(item => item.Id), page, ct);
                var items = new List<PlatformArchivePoint>(rows.Items.Count);
                foreach (var batch in rows.Items)
                {
                    items.Add(await GuardPointAsync(batch, ct));
                }
                return new(items, page, PAGE_SIZE, rows.Total, rows.NextPage);
            }
            default:
            {
                var jobs = await MedalJobsAsync(streamer.Id, from, to, asOf, page, ids, ct);
                var items = new List<PlatformArchivePoint>(jobs.Items.Count);
                foreach (var job in jobs.Items)
                {
                    items.Add(await MedalPointAsync(job, streamer.Uid.ToString(CultureInfo.InvariantCulture), asOf, ct));
                }
                return new(items, page, PAGE_SIZE, jobs.Total, jobs.NextPage);
            }
        }
    }

    private IMongoCollection<AudienceGuardSnapshot> Guards => context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION);
    private IMongoCollection<AudienceGuardMember> Members => context.Collection<AudienceGuardMember>(AudienceGuardMember.COLLECTION);
    private IMongoCollection<AudienceMedalSnapshot> Medals => context.Collection<AudienceMedalSnapshot>(AudienceMedalSnapshot.COLLECTION);

    internal static FilterDefinition<AudienceGuardSnapshot> GuardScope(Streamer streamer)
    {
        var uid = streamer.Uid.ToString(CultureInfo.InvariantCulture);
        return Builders<AudienceGuardSnapshot>.Filter.Where(item => item.RoomId == streamer.RoomId &&
            item.StreamerUid == uid && item.State == "Published" && item.PublishedAtUtc != null && item.FinishedAtUtc != null);
    }

    private async Task<PlatformArchivePoint> GuardPointAsync(AudienceGuardSnapshot batch, CancellationToken ct)
    {
        var counts = new long[4];
        long days = 0, daySamples = 0;
        using var cursor = await Members.Find(item => item.SnapshotId == batch.Id)
            .Project(item => new { item.GuardLevel, item.AccompanyDays }).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var item in cursor.Current)
            {
                counts[item.GuardLevel is >= 1 and <= 3 ? item.GuardLevel.Value : 0]++;
                if (item.AccompanyDays is { } value)
                {
                    days += value;
                    daySamples++;
                }
            }
        }
        return new(batch.Id, batch.FinishedAtUtc!.Value, batch.State, new Dictionary<string, decimal?>
        {
            ["governor"] = counts[1], ["admiral"] = counts[2], ["captain"] = counts[3], ["unknown"] = counts[0],
            ["accompanyDaysAverage"] = daySamples == 0 ? null : (decimal)days / daySamples
        }, batch.ExpectedCount is > 0 ? (decimal)counts.Sum() / batch.ExpectedCount.Value : null);
    }

    private async Task<PlatformArchivePage<AudienceMedalJob>> MedalJobsAsync(string streamerId, DateTime? from, DateTime? to, DateTime asOf,
        int page, string[]? ids, CancellationToken ct)
    {
        var filter = Builders<AudienceMedalJob>.Filter;
        var scope = await MedalJobsScopeAsync(streamerId, ct) &
                    TimeScope(filter, item => item.FinishedAtUtc, from, to, asOf);
        if (ids is not null)
        {
            scope &= filter.In(item => item.Id, ids);
        }
        return await ReadPageAsync(MedalJobs, scope, MedalJobOrder, page, ct);
    }

    internal async Task<IReadOnlyList<PlatformArchivePoint>> ReadDailyMedalsAsync(Streamer streamer, DateTime fromUtc,
        DateTime toUtc, TimeZoneInfo zone, CancellationToken ct)
    {
        var filter = Builders<AudienceMedalJob>.Filter;
        var scope = await MedalJobsScopeAsync(streamer.Id, ct) & TimeScope(filter, item => item.FinishedAtUtc, fromUtc, toUtc, toUtc);
        var dateSeen = new HashSet<DateOnly>();
        var points = new List<PlatformArchivePoint>();
        var uid = streamer.Uid.ToString(CultureInfo.InvariantCulture);
        using var cursor = await MedalJobs.Find(scope).Sort(MedalJobOrder)
            .Project(item => new AudienceMedalJob { Id = item.Id, FinishedAtUtc = item.FinishedAtUtc, State = item.State, Total = item.Total })
            .ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var job in cursor.Current)
            {
                if (dateSeen.Add(OperationsAnalyticsCalendar.GetOperatingDate(job.FinishedAtUtc!.Value, zone, 0)))
                {
                    points.Add(await MedalPointAsync(job, uid, toUtc, ct));
                }
            }
        }
        return points;
    }

    private IMongoCollection<AudienceMedalJob> MedalJobs => context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION);

    private static SortDefinition<AudienceMedalJob> MedalJobOrder => Builders<AudienceMedalJob>.Sort
        .Descending(item => item.FinishedAtUtc).Descending(item => item.Id);

    private async Task<FilterDefinition<AudienceMedalJob>> MedalJobsScopeAsync(string streamerId, CancellationToken ct)
    {
        var sessionIds = await context.Collection<BroadcastSession>("sessions").Find(item => item.StreamerId == streamerId)
            .Project(item => item.Id).ToListAsync(ct);
        var filter = Builders<AudienceMedalJob>.Filter;
        return filter.Where(item => item.Kind == "Session" && item.State == "Completed" && item.FinishedAtUtc != null) &
               filter.In(item => item.SessionId, sessionIds);
    }

    private async Task<PlatformArchivePoint> MedalPointAsync(AudienceMedalJob job, string uid, DateTime asOf,
        CancellationToken ct)
    {
        var metrics = new Dictionary<string, decimal?> { ["audience"] = job.Total, ["covered"] = 0, ["medalHolders"] = 0 };
        long covered = 0, holders = 0;
        using var cursor = await Medals.Find(MedalScope(job.Id, asOf)).Project(item => new AudienceMedalSnapshot
        {
            Id = item.Id, Uid = item.Uid, ObservedAtUtc = item.ObservedAtUtc, Status = item.Status,
            SameStateAsId = item.SameStateAsId, Medals = item.Medals
        }).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            var observations = cursor.Current.ToList();
            await medalStore.ResolveStatesAsync(observations, ct);
            foreach (var item in observations)
            {
                if (item.Status is not ("Complete" or "Partial" or "WornOnly"))
                {
                    continue;
                }
                covered++;
                if (item.Medals.FirstOrDefault(medal => medal.TargetUid == uid) is { } badge)
                {
                    holders++;
                    var key = "level" + badge.Level.ToString(CultureInfo.InvariantCulture);
                    metrics[key] = (metrics.GetValueOrDefault(key) ?? 0) + 1;
                }
            }
        }
        metrics["covered"] = covered;
        metrics["medalHolders"] = holders;
        return new(job.Id, job.FinishedAtUtc!.Value, job.State, metrics, job.Total > 0 ? (decimal)covered / job.Total : null);
    }

    private static FilterDefinition<AudienceMedalSnapshot> MedalScope(string jobId, DateTime asOfUtc) =>
        Builders<AudienceMedalSnapshot>.Filter.Regex(item => item.Id, new BsonRegularExpression("^" + Regex.Escape(jobId) + ":")) &
        Builders<AudienceMedalSnapshot>.Filter.Lte(item => item.ObservedAtUtc, asOfUtc);

    private static FilterDefinition<T> TimeScope<T>(FilterDefinitionBuilder<T> filter,
        System.Linq.Expressions.Expression<Func<T, DateTime?>> field, DateTime? from, DateTime? to, DateTime asOf)
    {
        var scope = filter.Lte(field, asOf);
        if (from is { } start)
        {
            scope &= filter.Gte(field, start);
        }
        if (to is { } end)
        {
            scope &= filter.Lt(field, end);
        }
        return scope;
    }

    private static FilterDefinition<T> TimeScope<T>(FilterDefinitionBuilder<T> filter,
        System.Linq.Expressions.Expression<Func<T, DateTime>> field, DateTime? from, DateTime? to, DateTime asOf)
    {
        var scope = filter.Lte(field, asOf);
        if (from is { } start)
        {
            scope &= filter.Gte(field, start);
        }
        if (to is { } end)
        {
            scope &= filter.Lt(field, end);
        }
        return scope;
    }

    private static async Task<PlatformArchivePage<T>> ReadPageAsync<T>(IMongoCollection<T> collection,
        FilterDefinition<T> filter, SortDefinition<T> sort, int page, CancellationToken ct)
    {
        var total = await collection.CountDocumentsAsync(filter, cancellationToken: ct);
        var offset = (page - 1) * PAGE_SIZE;
        var items = offset >= total ? [] : await collection.Find(filter).Sort(sort).Skip(offset).Limit(PAGE_SIZE).ToListAsync(ct);
        return new(items, page, PAGE_SIZE, total, (long)offset + PAGE_SIZE < total ? page + 1 : null);
    }

    private static PlatformArchivePage<TResult> Map<T, TResult>(PlatformArchivePage<T> page, Func<T, TResult> project) =>
        new(page.Items.Select(project).ToArray(), page.Page, page.PageSize, page.Total, page.NextPage);

    private async Task<Streamer> StreamerAsync(string id, CancellationToken ct)
    {
        if (!IsId(id))
        {
            throw Invalid();
        }
        return await context.Collection<Streamer>("streamers").Find(item => item.Id == id && item.Uid > 0).FirstOrDefaultAsync(ct)
               ?? throw Missing();
    }

    private static void Validate(string kind, string? bvid, DateTime? from, DateTime? to, int page)
    {
        EnsurePage(page);
        if (kind is not ("followers" or "videos" or "medals" or "guards") || from >= to ||
            (kind == "videos" ? !IsBvid(bvid) : bvid is not null))
        {
            throw Invalid();
        }
    }

    private static bool IsBvid(string? bvid) => bvid is { Length: 12 } &&
        bvid.StartsWith("BV", StringComparison.Ordinal) && bvid.All(char.IsAsciiLetterOrDigit);

    private static void EnsurePage(int page)
    {
        if (page is < 1 or > int.MaxValue / PAGE_SIZE)
        {
            throw Invalid();
        }
    }

    private static bool IsId(string id) => id.Length is > 0 and <= 128;
    private static InfrastructureException Invalid() => new(MessageCode.REQUEST_INVALID);
    private static InfrastructureException Missing() => new(MessageCode.REQUEST_ENDPOINT_NOT_FOUND, 404);
}
