using System.Globalization;
using System.Text.Json;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Storage;

namespace Yohuke.LiveRecorder.Infrastructure.DataCollection;

/// <summary>在平台采集写锁内预估或清理指定主播的历史观测。</summary>
public sealed class PlatformArchiveCleanupService(IMongoContext context, IAppPaths paths, StorageUsageService storage)
{
    /// <summary>按已完成批次或观测时间预览或执行清理，截止时刻本身保留。</summary>
    public async Task<long> RunAsync(string streamerId, string kind, bool all, DateTimeOffset? beforeUtc,
        bool preview, CancellationToken ct, long? expectedCount = null)
    {
        if (kind is not ("medals" or "guards" or "videos") || all == beforeUtc.HasValue || expectedCount < 0)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        await using var guard = await AcquireCommandLockAsync(context, paths, ct);
        var streamer = await context.Collection<Streamer>("streamers").Find(row => row.Id == streamerId && row.Uid > 0)
            .FirstOrDefaultAsync(ct) ?? throw new InfrastructureException(MessageCode.REQUEST_ENDPOINT_NOT_FOUND, 404);
        var journal = new PlatformArchiveCleanupJournal(streamer.Id, streamer.RoomId, streamer.Uid.ToString(CultureInfo.InvariantCulture),
            kind, beforeUtc?.UtcDateTime, false);
        var pruner = new PlatformArchivePruner(context, journal);
        var comments = kind == "videos" ? await pruner.CountCommentsAsync(ct) : 0;
        var count = comments + await pruner.PruneAsync(preview: true, ct);
        if (!preview && expectedCount.HasValue && count != expectedCount)
        {
            throw new InfrastructureException(MessageCode.ARCHIVE_CLEANUP_PREVIEW_CHANGED, 409);
        }
        if (count == 0 || preview)
        {
            return count;
        }
        if (kind == "videos" && await context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION)
            .Find(row => row.StreamerId == streamerId && row.IsActive && (row.Kind == PlatformCollectionAssignment.VIDEO_DIRECTORY ||
                row.Kind == PlatformCollectionAssignment.VIDEO_STATISTICS || row.Kind == PlatformCollectionAssignment.VIDEO_COMMENTS ||
                row.Kind == PlatformCollectionAssignment.VIDEO_REPLIES)).AnyAsync(ct))
        {
            throw new InfrastructureException(MessageCode.ARCHIVE_CLEANUP_COLLECTION_ACTIVE, 409);
        }
        var path = JournalPath(paths);
        journal = journal with { ResetComments = comments > 0 || kind == "videos" && all };
        await JsonFiles.WriteAsync(path, journal, ct);
        await CompleteAsync(context, path, journal, ct);
        storage.Invalidate();
        return count;
    }

    internal static async Task<FileStream> AcquireCommandLockAsync(IMongoContext context, IAppPaths paths, CancellationToken ct)
    {
        var guard = await MediaJobExecutionLock.AcquireAsync(paths, "audience-medal-commands", ct);
        try
        {
            var path = JournalPath(paths);
            if (File.Exists(path))
            {
                PlatformArchiveCleanupJournal? journal;
                await using (var input = File.OpenRead(path))
                {
                    journal = await JsonSerializer.DeserializeAsync<PlatformArchiveCleanupJournal>(input, JsonFiles.Options, ct);
                }
                await CompleteAsync(context, path, journal ?? throw new InvalidDataException("Invalid archive cleanup journal."), ct);
            }
            return guard;
        }
        catch
        {
            await guard.DisposeAsync();
            throw;
        }
    }

    private static async Task CompleteAsync(IMongoContext context, string path, PlatformArchiveCleanupJournal journal, CancellationToken ct)
    {
        await new PlatformArchivePruner(context, journal).PruneAsync(preview: false, ct);
        File.Delete(path);
    }

    private static string JournalPath(IAppPaths paths) => MediaPaths.Resolve(paths.RecordsDirectory,
        Path.Combine(".work", "platform-archive-cleanup.json"));
}
