using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.DataCollection;

internal sealed class PlatformArchivePruner(IMongoContext context, PlatformArchiveCleanupJournal scope)
{
    private IMongoCollection<PlatformCollectionJob> Jobs => context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
    private IMongoCollection<VideoCommentVersion> Comments => context.Collection<VideoCommentVersion>(VideoCommentVersion.COLLECTION);

    internal Task<long> PruneAsync(bool preview, CancellationToken ct) => scope.Kind switch
    {
        "medals" => MedalsAsync(preview, ct),
        "guards" => GuardsAsync(preview, ct),
        "videos" => VideosAsync(preview, ct),
        _ => throw new InvalidDataException("Unknown platform archive category.")
    };

    private async Task<long> MedalsAsync(bool preview, CancellationToken ct)
    {
        var sessions = context.Collection<BroadcastSession>("sessions");
        var jobs = context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION);
        var observations = context.Collection<AudienceMedalSnapshot>(AudienceMedalSnapshot.COLLECTION);
        var work = context.Collection<AudienceMedalWorkItem>("audience_medal_work");
        var filter = Builders<AudienceMedalJob>.Filter;
        var selected = filter.Ne(job => job.ArchiveDataPurged, true) &
            filter.Where(job => job.Kind == "Session" && job.State == "Completed" && job.FinishedAtUtc != null);
        if (scope.BeforeUtc is { } before)
        {
            selected &= filter.Lt(job => job.FinishedAtUtc, before);
        }
        long count = 0;
        using var rooms = await sessions.Find(row => row.StreamerId == scope.StreamerId)
            .Project(row => row.Id).ToCursorAsync(ct);
        while (await rooms.MoveNextAsync(ct))
        {
            foreach (var batch in rooms.Current.Chunk(256))
            {
                var window = selected & filter.In(job => job.SessionId, batch);
                if (preview)
                {
                    count += await jobs.CountDocumentsAsync(window, cancellationToken: ct);
                    continue;
                }
                using var cursor = await jobs.Find(window).Project(job => job.Id).ToCursorAsync(ct);
                while (await cursor.MoveNextAsync(ct))
                {
                    foreach (var id in cursor.Current)
                    {
                        var rows = Builders<AudienceMedalSnapshot>.Filter.Regex(row => row.Id,
                            new BsonRegularExpression("^" + Regex.Escape(id) + ":")) |
                            Builders<AudienceMedalSnapshot>.Filter.Eq(row => row.JobId, id);
                        await MaterializeMedalReferencesAsync(observations, rows, ct);
                        await observations.DeleteManyAsync(rows, ct);
                        await work.DeleteManyAsync(item => item.JobId == id, ct);
                        await jobs.UpdateOneAsync(job => job.Id == id,
                            Builders<AudienceMedalJob>.Update.Set(job => job.ArchiveDataPurged, true), cancellationToken: ct);
                    }
                }
            }
        }
        return count;
    }

    private static async Task MaterializeMedalReferencesAsync(IMongoCollection<AudienceMedalSnapshot> observations,
        FilterDefinition<AudienceMedalSnapshot> selected, CancellationToken ct)
    {
        var filter = Builders<AudienceMedalSnapshot>.Filter;
        using var cursor = await observations.Find(selected & filter.Eq(row => row.SameStateAsId, null)).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var batch in cursor.Current.Chunk(128))
            {
                var states = batch.ToDictionary(state => state.Id, StringComparer.Ordinal);
                var surviving = !selected & filter.In(row => row.Uid, batch.Select(row => row.Uid)) &
                    filter.In(row => row.SameStateAsId, states.Keys);
                var earliest = await observations.Aggregate().Match(surviving)
                    .SortBy(row => row.SameStateAsId).ThenBy(row => row.ObservedAtUtc).ThenBy(row => row.Id)
                    .Group(row => row.SameStateAsId, group => new { Original = group.Key, Replacement = group.First().Id })
                    .ToListAsync(ct);
                if (earliest.Count == 0)
                {
                    continue;
                }
                var update = Builders<AudienceMedalSnapshot>.Update;
                var promote = earliest.Select(anchor => new UpdateOneModel<AudienceMedalSnapshot>(
                    filter.Eq(row => row.Id, anchor.Replacement),
                    update.Unset(row => row.SameStateAsId).Set(row => row.Medals, states[anchor.Original!].Medals)));
                await observations.BulkWriteAsync(promote, cancellationToken: ct);
                var relink = earliest.Select(anchor => new UpdateManyModel<AudienceMedalSnapshot>(
                    !selected & filter.Eq(row => row.Uid, states[anchor.Original!].Uid) & filter.Eq(row => row.SameStateAsId, anchor.Original),
                    update.Set(row => row.SameStateAsId, anchor.Replacement)));
                await observations.BulkWriteAsync(relink, cancellationToken: ct);
            }
        }
    }

    private async Task<long> GuardsAsync(bool preview, CancellationToken ct)
    {
        var snapshots = context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION);
        var members = context.Collection<AudienceGuardMember>(AudienceGuardMember.COLLECTION);
        var work = context.Collection<AudienceGuardWork>("audience_guard_work");
        var filter = Builders<AudienceGuardSnapshot>.Filter;
        var unprocessed = filter.Ne(row => row.ArchiveDataPurged, true);
        if (!preview)
        {
            unprocessed |= filter.Eq(row => row.ArchiveCleanupPending, true);
        }
        var selected = unprocessed & filter.Where(row => row.RoomId == scope.RoomId &&
            row.StreamerUid == scope.StreamerUid && row.State == "Published" && row.FinishedAtUtc != null);
        if (scope.BeforeUtc is { } before)
        {
            selected &= filter.Lt(row => row.FinishedAtUtc, before);
        }
        if (preview)
        {
            return await snapshots.CountDocumentsAsync(selected, cancellationToken: ct);
        }
        using var cursor = await snapshots.Find(selected).Project(row => row.Id).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var ids in cursor.Current.Chunk(256))
            {
                var update = Builders<AudienceGuardSnapshot>.Update;
                await snapshots.UpdateManyAsync(row => ids.Contains(row.Id), update.Set(row => row.ArchiveDataPurged, true)
                    .Set(row => row.ArchiveCleanupPending, true).Set(row => row.MemberCount, 0)
                    .Unset(row => row.ExpectedCount), cancellationToken: ct);
                await members.DeleteManyAsync(row => ids.Contains(row.SnapshotId), ct);
                await work.DeleteManyAsync(row => ids.Contains(row.Id), ct);
                await snapshots.UpdateManyAsync(row => ids.Contains(row.Id), update.Unset(row => row.ArchiveCleanupPending),
                    cancellationToken: ct);
            }
        }
        return 0;
    }

    private async Task<long> VideosAsync(bool preview, CancellationToken ct)
    {
        var jobs = Builders<PlatformCollectionJob>.Filter;
        var directories = jobs.Ne(row => row.ArchiveDataPurged, true) & jobs.Where(row => row.StreamerId == scope.StreamerId &&
            row.Kind == PlatformCollectionAssignment.VIDEO_DIRECTORY && !row.IsActive);
        var statistics = context.Collection<PlatformVideoStatisticsSnapshot>(PlatformVideoStatisticsSnapshot.COLLECTION);
        var stats = Builders<PlatformVideoStatisticsSnapshot>.Filter.Eq(row => row.StreamerId, scope.StreamerId);
        if (scope.BeforeUtc is { } before)
        {
            directories &= jobs.Where(row => (row.ObservedAtUtc ?? row.FinishedAtUtc ?? row.CreatedAtUtc) < before);
            stats &= Builders<PlatformVideoStatisticsSnapshot>.Filter.Lt(row => row.ObservedAtUtc, before);
        }
        if (preview)
        {
            return await Jobs.CountDocumentsAsync(directories, cancellationToken: ct) +
                   await statistics.CountDocumentsAsync(stats, cancellationToken: ct);
        }
        var videos = context.Collection<PlatformVideo>(PlatformVideo.COLLECTION);
        using var cursor = await Jobs.Find(directories).Project(row => row.Id).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var ids in cursor.Current.Chunk(256))
            {
                await videos.DeleteManyAsync(row => row.StreamerId == scope.StreamerId && ids.Contains(row.DirectoryJobId), ct);
                await Jobs.UpdateManyAsync(row => ids.Contains(row.Id), Builders<PlatformCollectionJob>.Update
                    .Set(row => row.ArchiveDataPurged, true), cancellationToken: ct);
            }
        }
        await statistics.DeleteManyAsync(stats, ct);
        if (scope.ResetComments)
        {
            await ResetCommentProgressAsync(ct);
            await Comments.DeleteManyAsync(SelectedComments(), ct);
            await new VideoCommentArchive(context).RebuildAfterCleanupAsync(scope.StreamerId, ct);
        }
        return 0;
    }

    private async Task ResetCommentProgressAsync(CancellationToken ct)
    {
        var threads = context.Collection<PlatformCommentThread>(PlatformCommentThread.COLLECTION);
        var tasks = Builders<PlatformCollectionJob>.Filter.Where(row => row.StreamerId == scope.StreamerId && !row.IsActive &&
            (row.Kind == PlatformCollectionAssignment.VIDEO_COMMENTS || row.Kind == PlatformCollectionAssignment.VIDEO_REPLIES));
        var reset = Builders<PlatformCollectionJob>.Update.Set(row => row.ArchiveDataPurged, true);
        if (scope.BeforeUtc is null)
        {
            await Jobs.UpdateManyAsync(tasks, reset, cancellationToken: ct);
            await threads.DeleteManyAsync(row => row.StreamerId == scope.StreamerId, ct);
            return;
        }
        using var affected = await Comments.Aggregate(new AggregateOptions { AllowDiskUse = true })
            .Match(SelectedComments()).Group(row => row.Comment.Bvid, group => new { Bvid = group.Key }).ToCursorAsync(ct);
        while (await affected.MoveNextAsync(ct))
        {
            foreach (var batch in affected.Current.Chunk(256))
            {
                var filter = tasks & Builders<PlatformCollectionJob>.Filter.In(row => row.Bvid, batch.Select(item => item.Bvid));
                using var cursor = await Jobs.DistinctAsync(row => row.Aid, filter, cancellationToken: ct);
                var aids = await cursor.ToListAsync(ct);
                await threads.DeleteManyAsync(row => row.StreamerId == scope.StreamerId && aids.Contains(row.Aid), ct);
                await Jobs.UpdateManyAsync(filter, reset, cancellationToken: ct);
            }
        }
    }

    internal Task<long> CountCommentsAsync(CancellationToken ct) =>
        Comments.CountDocumentsAsync(SelectedComments(), cancellationToken: ct);

    private FilterDefinition<VideoCommentVersion> SelectedComments()
    {
        var filter = Builders<VideoCommentVersion>.Filter;
        var selected = filter.Eq(row => row.Comment.StreamerId, scope.StreamerId);
        if (scope.BeforeUtc is { } before)
        {
            selected &= filter.Lt(row => row.Comment.ObservedAtUtc, before);
        }
        return selected & filter.Ne(row => row.Comment.IsClearedParent, true);
    }
}
