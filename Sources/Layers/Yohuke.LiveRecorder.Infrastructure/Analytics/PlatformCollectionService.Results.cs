using System.Globalization;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

public sealed partial class PlatformCollectionService
{
    private async Task AcceptAsync(PlatformCollectionJob job, PlatformCollectionResult result, DateTime observedAt, CancellationToken ct)
    {
        var status = result.Status;
        switch (job.Kind)
        {
            case FOLLOWERS:
                await MarkPublicationStartedAsync(job, result.Status, ct);
                var snapshot = new PlatformFollowerSnapshot
                {
                    Id = job.Id, StreamerId = job.StreamerId, StreamerUid = job.StreamerUid,
                    ObservedAtUtc = observedAt, Followers = result.FollowerCount, Status = result.Status
                };
                snapshot = await InsertSnapshotAsync(Followers, snapshot, ct);
                observedAt = snapshot.ObservedAtUtc;
                status = snapshot.Status;
                break;
            case VIDEO_DIRECTORY:
                await AcceptDirectoryAsync(job, result.Directory!, observedAt, ct);
                return;
            case VIDEO_COMMENTS:
            case VIDEO_REPLIES:
                if (result.Comments is { } comments)
                {
                    await AcceptCommentsAsync(job, comments, observedAt, ct);
                }
                else
                {
                    await FinishAsync(job, "Unavailable", result.Error ?? "VisibilityUnavailable", ct);
                }
                return;
            case VIDEO_STATISTICS:
                var video = result.Video;
                var entry = await Videos.Find(row => row.DirectoryJobId == job.DirectoryJobId && row.Bvid == job.Bvid)
                    .Project(row => row.Aid).FirstOrDefaultAsync(ct);
                if (job.Bvid is null || entry is null || video is not null &&
                    (video.Bvid != job.Bvid || video.StreamerUid != job.StreamerUid || video.Aid != entry))
                {
                    await FinishAsync(job, "Failed", "SourceMismatch", ct);
                    return;
                }
                await MarkPublicationStartedAsync(job, result.Status, ct);
                var statistics = new PlatformVideoStatisticsSnapshot
                {
                    Id = job.Id, StreamerId = job.StreamerId, StreamerUid = job.StreamerUid,
                    Bvid = job.Bvid, ObservedAtUtc = observedAt, Views = video?.ViewCount, Likes = video?.LikeCount,
                    Coins = video?.CoinCount, Favorites = video?.FavoriteCount, Replies = video?.CommentCount, Status = result.Status
                };
                statistics = await InsertSnapshotAsync(Statistics, statistics, ct);
                observedAt = statistics.ObservedAtUtc;
                status = statistics.Status;
                break;
        }
        await UpdateJobAsync(job, JobUpdate.Set(row => row.ObservedAtUtc, observedAt), ct);
        await FinishAsync(job, status == "Complete" ? "Completed" : "Unavailable", status == result.Status ? result.Error : null, ct);
    }

    private async Task AcceptDirectoryAsync(PlatformCollectionJob job, PlatformVideoDirectory page, DateTime observedAt, CancellationToken ct)
    {
        if (page.Page != job.Page || job.TotalCount is { } expected && expected != page.TotalCount ||
            page.Videos.Any(video => video.StreamerUid != job.StreamerUid) ||
            page.Videos.FirstOrDefault() is { } first && job.LastVideoPublishedAtUtc is { } previous && first.PublishedAtUtc > previous)
        {
            await FinishAsync(job, "Failed", "DirectoryChanged", ct);
            return;
        }
        var rows = page.Videos.Where(video => job.VideoFromUtc is null || video.PublishedAtUtc >= job.VideoFromUtc)
            .Select(video => new PlatformVideo
            {
                Id = job.Id + ":" + video.Bvid, DirectoryJobId = job.Id, StreamerId = job.StreamerId,
                StreamerUid = job.StreamerUid, Bvid = video.Bvid, Aid = video.Aid, Title = video.Title,
                CoverUrl = video.CoverUrl, DurationSeconds = video.DurationSeconds,
                PublishedAtUtc = video.PublishedAtUtc, ObservedAtUtc = observedAt
            }).ToArray();
        if (rows.Length > 0)
        {
            await Videos.BulkWriteAsync(rows.Select(video => new ReplaceOneModel<PlatformVideo>(
                Builders<PlatformVideo>.Filter.Eq(row => row.Id, video.Id), video) { IsUpsert = true }), cancellationToken: ct);
        }
        var count = await Videos.CountDocumentsAsync(row => row.DirectoryJobId == job.Id, cancellationToken: ct);
        var passedCutoff = page.Videos.Length > rows.Length;
        var reachedEnd = (long)page.Page * page.PageSize >= page.TotalCount;
        if (!passedCutoff && (reachedEnd && count != page.TotalCount || !reachedEnd && page.Page >= MAX_PAGES))
        {
            await FinishAsync(job, "Failed", "IncompleteDirectory", ct);
            return;
        }
        var update = JobUpdate.Set(row => row.TotalCount, page.TotalCount).Set(row => row.ItemCount, (int)count)
            .Set(row => row.LastVideoPublishedAtUtc, page.Videos.LastOrDefault()?.PublishedAtUtc).Set(row => row.Error, null)
            .Set(row => row.CompletedTokenHash, job.LeaseTokenHash);
        if (passedCutoff || reachedEnd)
        {
            await MarkPublicationStartedAsync(job, "Complete", ct);
            var filter = Builders<Streamer>.Filter;
            var statisticsSkipped = await Streamers.Find(filter.Eq(row => row.Id, job.StreamerId) &
                filter.Eq(row => row.AutomaticCollection.VideoStatistics, false)).AnyAsync(ct);
            var publishedAt = Now;
            await UpdateJobAsync(job, update.Set(row => row.DirectoryComplete, true).Set(row => row.ObservedAtUtc, observedAt)
                .Set(row => row.State, "Completed").Set(row => row.IsActive, false)
                .Set(row => row.AutomaticStatisticsSkipped, statisticsSkipped)
                .Set(row => row.FinishedAtUtc, publishedAt).Set(row => row.PublishedAtUtc, publishedAt), ct);
        }
        else
        {
            await UpdateJobAsync(job, update.Set(row => row.Page, page.Page + 1).Set(row => row.Attempts, 0)
                .Set(row => row.State, "Running").Set(row => row.DueAtUtc, Now), ct);
        }
    }

    private Task MarkPublicationStartedAsync(PlatformCollectionJob job, string status, CancellationToken ct) =>
        status == "Complete" && job.PublishingStartedAtUtc is null
            ? UpdateJobAsync(job, JobUpdate.Set(row => row.PublishingStartedAtUtc, Now), ct)
            : Task.CompletedTask;

    private static async Task<T> InsertSnapshotAsync<T>(IMongoCollection<T> collection, T snapshot, CancellationToken ct)
        where T : Entity
    {
        try
        {
            await collection.InsertOneAsync(snapshot, cancellationToken: ct);
            return snapshot;
        }
        catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return await collection.Find(row => row.Id == snapshot.Id).SingleAsync(ct);
        }
    }

    private async Task ResumeStatisticsAsync(Streamer streamer, string? latestDirectoryId, bool automatic, CancellationToken ct)
    {
        var uid = streamer.Uid.ToString(CultureInfo.InvariantCulture);
        var dispatch = JobFilter.Ne(row => row.StatisticsBatchId, null);
        if (automatic)
        {
            dispatch |= JobFilter.Ne(row => row.AutomaticStatisticsSkipped, true) & JobFilter.Where(row =>
                row.PublishedAtUtc != null && row.StatisticsScheduledAtUtc == null);
        }
        using var cursor = await Jobs.Find(PublishedDirectories(streamer.Id, null) & dispatch & JobFilter.Where(row =>
            row.Id != latestDirectoryId && row.StreamerUid == uid && row.StatisticsDispatchCancelledAtUtc == null)).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var directory in cursor.Current)
            {
                await EnqueueStatisticsAsync(directory, ct);
            }
        }
    }

    private Task CancelStatisticsDispatchAsync(string streamerId, DateTime cancelledAt, CancellationToken ct) =>
        Jobs.UpdateManyAsync(PublishedDirectories(streamerId, null) & JobFilter.Where(row =>
            row.ItemCount > 0 && row.StatisticsDispatchCancelledAtUtc == null) &
            (JobFilter.Ne(row => row.StatisticsBatchId, null) | JobFilter.Ne(row => row.AutomaticStatisticsSkipped, true) &
                JobFilter.Where(row => row.PublishedAtUtc != null && row.StatisticsScheduledAtUtc == null)),
            JobUpdate.Set(row => row.StatisticsDispatchCancelledAtUtc, cancelledAt), cancellationToken: ct);

    private async Task EnqueueStatisticsAsync(PlatformCollectionJob directory, CancellationToken ct)
    {
        var existingBatch = directory.StatisticsDispatchCancelledAtUtc is null ? directory.StatisticsBatchId : null;
        if (existingBatch is null && await Jobs.Find(row => row.DirectoryJobId == directory.Id &&
            (row.Kind == VIDEO_STATISTICS || row.Kind == VIDEO_COMMENTS || row.Kind == VIDEO_REPLIES) && row.IsActive).AnyAsync(ct))
        {
            return;
        }

        var batchId = existingBatch ?? Guid.NewGuid().ToString("N");
        var startedAt = existingBatch is null ? Now : directory.StatisticsBatchStartedAtUtc ?? Now;
        var commentsEnabled = (existingBatch is null || directory.CollectVideoComments) && KindEnabled(await PolicyAsync(ct), VIDEO_COMMENTS);
        if (existingBatch is null)
        {
            await UpdateJobAsync(directory, JobUpdate.Set(row => row.StatisticsBatchId, batchId)
                .Set(row => row.CollectVideoComments, commentsEnabled)
                .Set(row => row.AutomaticStatisticsSkipped, false)
                .Set(row => row.StatisticsBatchStartedAtUtc, startedAt).Set(row => row.StatisticsDispatchCancelledAtUtc, null), ct);
        }
        using var cursor = await Videos.Find(row => row.DirectoryJobId == directory.Id, new FindOptions { BatchSize = 128 })
            .ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            var videos = cursor.Current.ToArray();
            var work = videos.Select(video =>
            {
                var bvid = video.Bvid;
                var id = batchId + ":" + bvid;
                return new UpdateOneModel<PlatformCollectionJob>(JobFilter.Eq(row => row.Id, id),
                    JobUpdate.SetOnInsert(row => row.StreamerId, directory.StreamerId).SetOnInsert(row => row.StreamerUid, directory.StreamerUid)
                        .SetOnInsert(row => row.Bvid, bvid).SetOnInsert(row => row.DirectoryJobId, directory.Id)
                        .SetOnInsert(row => row.StatisticsBatchId, batchId)
                        .SetOnInsert(row => row.Kind, VIDEO_STATISTICS).SetOnInsert(row => row.State, "Queued")
                        .SetOnInsert(row => row.Page, 1).SetOnInsert(row => row.IsActive, true)
                        .SetOnInsert(row => row.CreatedAtUtc, startedAt).SetOnInsert(row => row.DueAtUtc, startedAt)) { IsUpsert = true };
            }).ToArray();
            if (work.Length > 0)
            {
                await Jobs.BulkWriteAsync(work, cancellationToken: ct);
                if (commentsEnabled)
                {
                    await EnqueueVideoCommentsAsync(directory, videos, batchId, startedAt, ct);
                }
            }
        }
        var prefix = batchId + ":";
        var hasChildren = await Jobs.Find(row => row.DirectoryJobId == directory.Id && row.Kind == VIDEO_STATISTICS &&
            (row.StatisticsBatchId == batchId || row.Id.StartsWith(prefix))).AnyAsync(ct);
        var dispatched = JobUpdate.Set(row => row.StatisticsScheduledAtUtc, startedAt)
            .Set(row => row.StatisticsBatchId, null).Set(row => row.StatisticsBatchStartedAtUtc, null);
        if (hasChildren)
        {
            dispatched = dispatched.Set(row => row.LastStatisticsBatchId, batchId);
        }
        await UpdateJobAsync(directory, dispatched, ct);
    }

    private static void Validate(PlatformCollectionResult result)
    {
        var successful = result.Status is "Complete" or "Running";
        if (result.Status is not ("Complete" or "Running" or "Failed" or "RateLimited" or "Unavailable") ||
            result.Status == "Running" && (!result.HasMorePages() || result.Error is not null) ||
            result.Kind is not (FOLLOWERS or VIDEO_DIRECTORY or VIDEO_STATISTICS or VIDEO_COMMENTS or VIDEO_REPLIES) ||
            result.Comments is not null && (!successful || result.Kind is not (VIDEO_COMMENTS or VIDEO_REPLIES)) ||
            result.RetryAfterSeconds is < 0 or > 86400 ||
            result.RetryAfterSeconds is not null && result.Status != "RateLimited" ||
            result.Error is { } error && (error.Length is < 1 or > 64 || !error.All(char.IsAsciiLetter)) ||
            !successful && (result.FollowerCount is not null || result.Directory is not null || result.Video is not null))
        {
            throw Invalid();
        }
        if (!successful)
        {
            return;
        }
        var valid = result.Kind switch
        {
            FOLLOWERS => result.FollowerCount is >= 0 && result.Directory is null && result.Video is null,
            VIDEO_DIRECTORY => result.FollowerCount is null && result.Video is null &&
                result.Directory is { } directory && ValidDirectory(directory),
            VIDEO_STATISTICS => result.FollowerCount is null && result.Directory is null &&
                result.Video is { } video && ValidStatistics(video),
            VIDEO_COMMENTS or VIDEO_REPLIES => result.FollowerCount is null && result.Directory is null && result.Video is null &&
                result.Comments is { } page && ValidComments(result.Kind, page),
            _ => false
        };
        if (!valid)
        {
            throw Invalid();
        }
    }

    private static bool ValidDirectory(PlatformVideoDirectory page)
    {
        if (page.Page is < 1 or > MAX_PAGES || page.PageSize != PAGE_SIZE || page.TotalCount < 0 ||
            page.Videos is null || page.Videos.Length > PAGE_SIZE || page.Videos.Length > page.TotalCount ||
            page.TotalCount > (long)(page.Page - 1) * PAGE_SIZE && page.Videos.Length == 0)
        {
            return false;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var previous = DateTime.MaxValue;
        foreach (var item in page.Videos)
        {
            if (item is null || !ValidBvid(item.Bvid) || !seen.Add(item.Bvid) || !NumericId(item.Aid) ||
                !NumericId(item.StreamerUid) || string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 512 ||
                item.PublishedAtUtc.Kind != DateTimeKind.Utc || item.PublishedAtUtc > previous ||
                item.DurationSeconds is < 0 || !ValidCover(item.CoverUrl))
            {
                return false;
            }
            previous = item.PublishedAtUtc;
        }
        return true;
    }

    private static bool ValidStatistics(PlatformVideoStatistics video) =>
        ValidBvid(video.Bvid) && NumericId(video.Aid) && NumericId(video.StreamerUid) &&
        video.ViewCount is not < 0 && video.LikeCount is not < 0 && video.CoinCount is not < 0 &&
        video.FavoriteCount is not < 0 && video.CommentCount is not < 0 &&
        (video.ViewCount is not null || video.LikeCount is not null || video.CoinCount is not null ||
            video.FavoriteCount is not null || video.CommentCount is not null);

    private static bool ValidBvid(string value) => value is { Length: 12 } && value.StartsWith("BV", StringComparison.Ordinal) &&
        value.AsSpan(2).ToString().All(char.IsAsciiLetterOrDigit);

    private static bool NumericId(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
        id > 0 && id.ToString(CultureInfo.InvariantCulture) == value;

    private static bool ValidCover(string? value) => value is null || value.Length <= 2048 &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && string.IsNullOrEmpty(uri.UserInfo);
}
