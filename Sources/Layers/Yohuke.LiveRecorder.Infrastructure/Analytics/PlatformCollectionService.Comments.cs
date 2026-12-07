using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

public sealed partial class PlatformCollectionService
{
    private const int ROTATING_THREADS_PER_VIDEO = 4;
    private static readonly TimeSpan CommentOverlap = TimeSpan.FromDays(1);
    private static readonly UpdateDefinitionBuilder<PlatformCommentThread> ThreadUpdate = Builders<PlatformCommentThread>.Update;
    private IMongoCollection<PlatformCommentThread> Threads => context.Collection<PlatformCommentThread>(PlatformCommentThread.COLLECTION);

    private async Task EnqueueVideoCommentsAsync(PlatformCollectionJob directory, IReadOnlyList<PlatformVideo> videos,
        string batchId, DateTime startedAt, CancellationToken ct)
    {
        var aids = videos.Select(video => video.Aid).ToArray();
        using var cursor = await Jobs.DistinctAsync(row => row.Aid, row => row.StreamerId == directory.StreamerId &&
            row.StatisticsBatchId != batchId && row.IsActive && (row.Kind == VIDEO_COMMENTS || row.Kind == VIDEO_REPLIES) &&
            aids.Contains(row.Aid!), cancellationToken: ct);
        var inFlight = (await cursor.ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var eligible = videos.Where(video => !inFlight.Contains(video.Aid)).ToArray();
        if (eligible.Length == 0)
        {
            return;
        }
        var checkpoints = await ReadCommentCheckpointsAsync(directory.StreamerId, eligible, ct);
        var work = eligible.Select(video =>
        {
            var cutoff = checkpoints.GetValueOrDefault(video.Bvid) - CommentOverlap;
            var id = $"{batchId}:comments:{video.Bvid}";
            return new UpdateOneModel<PlatformCollectionJob>(JobFilter.Eq(row => row.Id, id),
                JobUpdate.SetOnInsert(row => row.Kind, VIDEO_COMMENTS).SetOnInsert(row => row.StreamerId, directory.StreamerId)
                    .SetOnInsert(row => row.StreamerUid, directory.StreamerUid).SetOnInsert(row => row.DirectoryJobId, directory.Id)
                    .SetOnInsert(row => row.Provenance, directory.Provenance)
                    .SetOnInsert(row => row.StatisticsBatchId, batchId).SetOnInsert(row => row.Bvid, video.Bvid)
                    .SetOnInsert(row => row.Aid, video.Aid).SetOnInsert(row => row.VideoTitle, video.Title)
                    .SetOnInsert(row => row.CommentCutoffUtc, cutoff).SetOnInsert(row => row.Page, 1)
                    .SetOnInsert(row => row.State, "Queued").SetOnInsert(row => row.IsActive, true)
                    .SetOnInsert(row => row.CreatedAtUtc, startedAt).SetOnInsert(row => row.DueAtUtc, startedAt))
            {
                IsUpsert = true
            };
        });
        await Jobs.BulkWriteAsync(work, cancellationToken: ct);
    }

    private async Task<Dictionary<string, DateTime?>> ReadCommentCheckpointsAsync(string streamerId,
        IReadOnlyList<PlatformVideo> videos, CancellationToken ct)
    {
        var archiveStarts = await commentArchive.ReadRootArchiveStartsAsync(streamerId, videos.Select(video => video.Bvid), ct);
        if (archiveStarts.Count == 0)
        {
            return new(StringComparer.Ordinal);
        }

        var scopes = videos.Where(video => archiveStarts.ContainsKey(video.Bvid)).Select(video =>
        {
            var archivedAt = archiveStarts[video.Bvid];
            return JobFilter.Eq(row => row.Aid, video.Aid) & JobFilter.Eq(row => row.Bvid, video.Bvid) &
                (JobFilter.Gte(row => row.FirstCommentPageReceivedAtUtc, archivedAt) |
                    (JobFilter.Eq(row => row.FirstCommentPageReceivedAtUtc, null) & JobFilter.Gte(row => row.FinishedAtUtc, archivedAt)));
        });
        var completed = JobFilter.Ne(row => row.ArchiveDataPurged, true) & JobFilter.Where(row => row.StreamerId == streamerId && row.Kind == VIDEO_COMMENTS && row.State == "Completed");
        var checkpoints = await Jobs.Aggregate().Match(completed & JobFilter.Or(scopes))
            .Group(row => row.Bvid, group => new
            {
                Bvid = group.Key,
                Newest = group.Max(row => row.NewestCommentUtc),
                LastFullScan = group.Max(row => row.CommentCutoffUtc == null ? row.FinishedAtUtc : null)
            }).ToListAsync(ct);
        return checkpoints.Where(row => row.LastFullScan is not null)
            .ToDictionary(row => row.Bvid!, row => row.Newest, StringComparer.Ordinal);
    }

    private async Task AcceptCommentsAsync(PlatformCollectionJob job, PlatformCommentPage page, DateTime observedAt, CancellationToken ct)
    {
        if (page.Aid != job.Aid || page.RootRpid != job.RootRpid || page.Page != job.Page || job.Bvid is null ||
            (page.NextCursor is not null && page.NextCursor == job.CommentCursor))
        {
            throw Invalid(409);
        }
        var receivedAt = Now;
        await commentArchive.WritePageAsync(job, page, observedAt, ct, receivedAt);
        var isRoot = job.Kind == VIDEO_COMMENTS;
        if (isRoot)
        {
            foreach (var comment in page.Items)
            {
                await TrackThreadAsync(job, comment, ct);
            }
        }
        var passedCutoff = isRoot && job.Page > 1 && job.CommentCutoffUtc.HasValue && page.Items.Length > 0 &&
            page.Items.All(item => item.PublishedAtUtc < job.CommentCutoffUtc);
        var more = page.HasMore && !passedCutoff;
        var incompletePages = job.IncompleteReplyPages + (page.HasSkippedReplies ? 1 : 0);
        var update = JobUpdate.Set(row => row.CompletedTokenHash, job.LeaseTokenHash)
            .Set(row => row.ObservedAtUtc, observedAt).Set(row => row.Error, null)
            .Set(row => row.CompletedPages, job.Page - incompletePages).Inc(row => row.ItemCount, page.Items.Length);
        if (page.HasSkippedReplies)
        {
            update = update.Set(row => row.IncompleteReplyPages, incompletePages);
        }
        if (isRoot && job.Page == 1)
        {
            update = update.Set(row => row.FirstCommentPageReceivedAtUtc, receivedAt);
        }
        if (isRoot && page.Items.Length > 0)
        {
            update = update.Max(row => row.NewestCommentUtc, page.Items.Max(row => row.PublishedAtUtc));
        }
        if (more)
        {
            await UpdateJobAsync(job, update.Set(row => row.CommentCursor, page.NextCursor)
                .Set(row => row.Page, checked(job.Page + 1)).Set(row => row.Attempts, 0)
                .Set(row => row.DueAtUtc, Now).Set(row => row.State, "Running"), ct);
            return;
        }
        if (isRoot && job.CommentCutoffUtc.HasValue)
        {
            var roots = job.RotatingRootRpids;
            if (roots is null)
            {
                roots = (await Threads.Find(row => row.StreamerId == job.StreamerId && row.Aid == job.Aid &&
                        row.LastAttemptedAtUtc < job.CreatedAtUtc)
                    .SortBy(row => row.LastAttemptedAtUtc).ThenBy(row => row.CreatedAtUtc).ThenBy(row => row.Id)
                    .Limit(ROTATING_THREADS_PER_VIDEO).Project(row => row.Rpid).ToListAsync(ct)).ToArray();
                await UpdateJobAsync(job, JobUpdate.Set(row => row.RotatingRootRpids, roots), ct);
            }
            var threadIds = roots.Select(rpid => ThreadId(job, rpid)).ToArray();
            var threads = await Threads.Find(row => threadIds.Contains(row.Id)).ToListAsync(ct);
            foreach (var thread in threads)
            {
                await QueueRepliesAsync(job, thread, ct);
            }
        }
        if (!isRoot && incompletePages == 0)
        {
            var threadId = ThreadId(job, job.RootRpid!);
            await Threads.UpdateOneAsync(row => row.Id == threadId,
                ThreadUpdate.Set(row => row.ScannedReplyCount, job.ExpectedReplyCount).Max(row => row.LastCheckedAtUtc, observedAt),
                cancellationToken: ct);
        }
        var finished = Now;
        update = update.Set(row => row.IsActive, false).Set(row => row.FinishedAtUtc, finished);
        await UpdateJobAsync(job, incompletePages > 0
            ? update.Set(row => row.State, "Skipped")
            : update.Set(row => row.State, "Completed").Set(row => row.PublishedAtUtc, finished), ct);
    }

    private async Task TrackThreadAsync(PlatformCollectionJob job, PlatformCommentItem item, CancellationToken ct)
    {
        var id = ThreadId(job, item.Rpid);
        var thread = await Threads.FindOneAndUpdateAsync(row => row.Id == id,
            ThreadUpdate.SetOnInsert(row => row.StreamerId, job.StreamerId).SetOnInsert(row => row.Aid, job.Aid!)
                .SetOnInsert(row => row.Rpid, item.Rpid).SetOnInsert(row => row.CreatedAtUtc, Now)
                .SetOnInsert(row => row.LastAttemptedAtUtc, DateTime.UnixEpoch).Set(row => row.ReplyCount, item.ReplyCount),
            new FindOneAndUpdateOptions<PlatformCommentThread> { IsUpsert = true, ReturnDocument = ReturnDocument.After }, ct);
        if (item.ReplyCount != 0 && (job.CommentCutoffUtc is null || item.ReplyCount is null || item.ReplyCount != thread.ScannedReplyCount))
        {
            await QueueRepliesAsync(job, thread, ct);
        }
    }

    private async Task QueueRepliesAsync(PlatformCollectionJob job, PlatformCommentThread thread, CancellationToken ct)
    {
        var child = new PlatformCollectionJob
        {
            Id = $"{job.StatisticsBatchId}:replies:{job.Bvid}:{thread.Rpid}", Kind = VIDEO_REPLIES,
            StreamerId = job.StreamerId, StreamerUid = job.StreamerUid, DirectoryJobId = job.DirectoryJobId,
            Provenance = job.Provenance,
            StatisticsBatchId = job.StatisticsBatchId, Bvid = job.Bvid, Aid = job.Aid, VideoTitle = job.VideoTitle,
            RootRpid = thread.Rpid, ExpectedReplyCount = thread.ReplyCount, CreatedAtUtc = job.CreatedAtUtc, DueAtUtc = Now
        };
        await InsertSnapshotAsync(Jobs, child, ct);
    }

    private static string ThreadId(PlatformCollectionJob job, string rpid) => $"{job.StreamerId}:{job.Aid}:{rpid}";

    private static bool ValidComments(string kind, PlatformCommentPage page)
    {
        var isRoot = kind == VIDEO_COMMENTS;
        var size = isRoot ? PlatformCollectionAssignment.COMMENT_ROOT_PAGE_SIZE : PlatformCollectionAssignment.COMMENT_PAGE_SIZE;
        var maxItems = size + (isRoot && page.Page == 1 ? PlatformCollectionAssignment.MAX_PINNED_COMMENTS : 0);
        if (!NumericId(page.Aid) || page.Page is < 1 or int.MaxValue || page.PageSize != size || page.Items is null ||
            page.Items.Length > maxItems || (isRoot ? page.RootRpid is not null : !NumericId(page.RootRpid!)) ||
            (isRoot && page.HasMore ? string.IsNullOrWhiteSpace(page.NextCursor) || page.NextCursor.Length > 2048 : page.NextCursor is not null) ||
            isRoot && page.HasSkippedReplies || page.HasMore && page.Items.Length == 0 && !page.HasSkippedReplies)
        {
            return false;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return page.Items.All(item => item is not null && NumericId(item.Rpid) && seen.Add(item.Rpid) && NumericId(item.Uid) &&
            item.RootRpid == page.RootRpid && (isRoot ? item.ParentRpid is null : NumericId(item.ParentRpid!) &&
                item.Rpid != item.ParentRpid && item.Rpid != item.RootRpid) &&
            item.Name is { Length: <= 128 } && item.Text is { Length: <= 4096 } &&
            item.PublishedAtUtc.Kind == DateTimeKind.Utc && item.PublishedAtUtc >= DateTime.UnixEpoch &&
            item.Likes is not < 0 && item.ReplyCount is not < 0 && ValidCommentEmoticons(item));
    }

    private static bool ValidCommentEmoticons(PlatformCommentItem item)
    {
        if (item.Emoticons is not { } emoticons)
        {
            return true;
        }
        if (emoticons.Length > PlatformCommentEmoticon.MAX_COUNT)
        {
            return false;
        }
        var markers = new HashSet<string>(StringComparer.Ordinal);
        return emoticons.All(emoticon => emoticon is { Url: { Length: > 0 } } &&
            PlatformCommentEmoticon.IsMarker(emoticon.Text) && markers.Add(emoticon.Text) &&
            item.Text.Contains(emoticon.Text, StringComparison.Ordinal) &&
            PlatformCommentEmoticon.NormalizeUrl(emoticon.Url) == emoticon.Url);
    }
}
