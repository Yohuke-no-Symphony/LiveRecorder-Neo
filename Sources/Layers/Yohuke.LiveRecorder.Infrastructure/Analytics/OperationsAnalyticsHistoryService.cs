using System.Globalization;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>维护报表所有者的私有历史和关联成品清理。</summary>
public sealed class OperationsAnalyticsHistoryService
{
    internal const string DELETED_STATE = "Deleted";
    private const int PAGE_SIZE = 24;
    private readonly IMongoContext context;
    private readonly OperationsAnalyticsIndexStore indexes;
    private readonly IAppPaths paths;
    private readonly ILogger<OperationsAnalyticsHistoryService> logger;

    internal OperationsAnalyticsHistoryService(IMongoContext context, OperationsAnalyticsIndexStore indexes,
        IAppPaths paths, ILogger<OperationsAnalyticsHistoryService> logger)
    {
        this.context = context;
        this.indexes = indexes;
        this.paths = paths;
        this.logger = logger;
    }

    private IMongoCollection<OperationsAnalyticsJob> Jobs => context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);
    private IMongoCollection<AiAnalysisJob> AiJobs => context.Collection<AiAnalysisJob>("ai_analysis_jobs");

    /// <summary>按创建时间分页读取当前账号创建的报表。</summary>
    public async Task<OperationsAnalyticsHistoryPage> ListAsync(string ownerId, int page, CancellationToken cancellationToken,
        string? type = null, DateTime? asOfUtc = null)
    {
        var offset = ((long)page - 1) * PAGE_SIZE;
        if (page < 1 || offset > int.MaxValue)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }

        var filter = Owned(ownerId) & Builders<OperationsAnalyticsJob>.Filter.Where(job => job.State != DELETED_STATE && job.ReportQuery != null);
        if (asOfUtc is { } cutoff)
        {
            filter &= Builders<OperationsAnalyticsJob>.Filter.Lte(job => job.CreatedAtUtc, cutoff);
        }
        filter = type switch
        {
            null => filter,
            "room" => filter & Builders<OperationsAnalyticsJob>.Filter.Eq(job => job.ReportQuery!.Uid, null),
            "user" => filter & Builders<OperationsAnalyticsJob>.Filter.Ne(job => job.ReportQuery!.Uid, null),
            _ => throw new InfrastructureException(MessageCode.REQUEST_INVALID)
        };
        var jobsTask = Jobs.Find(filter).SortByDescending(job => job.CreatedAtUtc).ThenByDescending(job => job.Id)
            .Skip((int)offset).Limit(PAGE_SIZE).ToListAsync(cancellationToken);
        var countTask = Jobs.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
        await Task.WhenAll(jobsTask, countTask);
        var jobs = await jobsTask;
        var total = await countTask;
        if (jobs.Count == 0)
        {
            return new([], page, PAGE_SIZE, total);
        }

        var terminalIds = jobs.Where(job => IsTerminal(job.State)).Select(job => job.Id).ToArray();
        var busyTask = AiJobs.Find(Linked(ownerId, terminalIds) & ActiveAiJobs()).Project(job => job.OperationsReportId)
            .ToListAsync(cancellationToken);
        var avatarsTask = ReadMissingAvatarsAsync(jobs, cancellationToken);
        await Task.WhenAll(busyTask, avatarsTask);
        var busy = (await busyTask).ToHashSet(StringComparer.Ordinal);
        var avatars = await avatarsTask;
        var items = jobs.Select(job => new OperationsAnalyticsHistoryItem(job.Id, job.Title, job.ReportQuery!,
            job.ReportRooms.Select(room => room.AvatarUrl is null && avatars.TryGetValue(room.Id, out var avatar)
                ? room with { AvatarUrl = avatar } : room).ToArray(),
            job.ReportTimeZone ?? "UTC", job.CreatedAtUtc, job.FinishedAtUtc,
            job.State == "Completed" ? OperationsAnalyticsReportService.PublishedStatus(job.ReportCoverage) : job.State,
            IsTerminal(job.State) && !busy.Contains(job.Id))).ToArray();
        return new(items, page, PAGE_SIZE, total);
    }

    /// <summary>删除已结束的报表，并撤销其历史快照和关联 AI 结果。</summary>
    public async Task DeleteAsync(string id, string ownerId, CancellationToken cancellationToken)
    {
        var filter = Owned(ownerId) & Builders<OperationsAnalyticsJob>.Filter.Eq(job => job.Id, id);
        if (!await Jobs.Find(filter).AnyAsync(cancellationToken))
        {
            throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_NOT_FOUND, 404);
        }

        await using var guard = await indexes.LockAsync(id, cancellationToken);
        var job = await Jobs.Find(filter).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_NOT_FOUND, 404);
        if (job.State != DELETED_STATE)
        {
            if (!IsTerminal(job.State) || await AiJobs.Find(Linked(ownerId, [id]) & ActiveAiJobs()).AnyAsync(cancellationToken))
            {
                throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_DELETE_BUSY, 409);
            }
            await Jobs.UpdateOneAsync(filter, Builders<OperationsAnalyticsJob>.Update
                .Set(value => value.State, DELETED_STATE).Set(value => value.LeaseUntilUtc, null)
                .Set(value => value.LeaseTokenHash, null).Set(value => value.WorkerCredentialHash, null),
                cancellationToken: cancellationToken);
        }
        await CleanupAsync(job, cancellationToken);
    }

    internal async Task CleanupPendingAsync(CancellationToken cancellationToken)
    {
        var deleted = Builders<OperationsAnalyticsJob>.Filter.Where(job =>
            job.Kind == OperationsAnalyticsAssignment.BUILD_REPORT && job.State == DELETED_STATE);
        var pending = await Jobs.Find(deleted).SortBy(job => job.LastProgressAtUtc).Limit(8)
            .Project(job => job.Id).ToListAsync(cancellationToken);
        foreach (var id in pending)
        {
            await using var guard = await indexes.LockAsync(id, cancellationToken);
            var job = await Jobs.Find(deleted & Builders<OperationsAnalyticsJob>.Filter.Eq(value => value.Id, id))
                .FirstOrDefaultAsync(cancellationToken);
            if (job is not null)
            {
                await CleanupAsync(job, cancellationToken);
            }
        }
    }

    private async Task CleanupAsync(OperationsAnalyticsJob job, CancellationToken cancellationToken)
    {
        try
        {
            var linked = Linked(job.OwnerId!, [job.Id]);
            var aiIds = await AiJobs.Find(linked).Project(value => value.Id).ToListAsync(cancellationToken);
            foreach (var id in aiIds)
            {
                await using var guard = await AiJobExecutionService.LockJobAsync(paths, id, cancellationToken);
                var directory = Path.GetDirectoryName(MediaPaths.Resolve(paths.DataDirectory, Path.Combine("ai", "contexts", id, ".context")))!;
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
                await new AiAudienceToolReceiptStore(context).DeleteAsync(id, cancellationToken);
                await AiJobs.DeleteOneAsync(linked & Builders<AiAnalysisJob>.Filter.Eq(value => value.Id, id), cancellationToken);
            }
            indexes.DeleteReport(job);
            await Jobs.DeleteOneAsync(value => value.Kind == OperationsAnalyticsAssignment.BUILD_REPORT && value.Id == job.Id &&
                value.OwnerId == job.OwnerId && value.State == DELETED_STATE, cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or MongoException or InfrastructureException)
        {
            logger.LogWarning("Operations report {ReportId} deletion will retry ({ErrorType}).", job.Id, error.GetType().Name);
            await Jobs.UpdateOneAsync(value => value.Id == job.Id && value.State == DELETED_STATE,
                Builders<OperationsAnalyticsJob>.Update.Set(value => value.LastProgressAtUtc, DateTime.UtcNow),
                cancellationToken: cancellationToken);
        }
    }

    private async Task<IReadOnlyDictionary<string, string?>> ReadMissingAvatarsAsync(IReadOnlyList<OperationsAnalyticsJob> jobs,
        CancellationToken cancellationToken)
    {
        var roomIds = jobs.SelectMany(job => job.ReportRooms).Where(room => room.AvatarUrl is null).Select(room => room.Id)
            .Distinct(StringComparer.Ordinal).Select(id => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0)
            .Where(id => id > 0).ToArray();
        if (roomIds.Length == 0)
        {
            return new Dictionary<string, string?>(StringComparer.Ordinal);
        }
        var streamers = await context.Collection<Streamer>("streamers").Find(streamer => roomIds.Contains(streamer.RoomId))
            .SortBy(streamer => streamer.Id).ToListAsync(cancellationToken);
        return streamers.DistinctBy(streamer => streamer.RoomId).ToDictionary(
            streamer => streamer.RoomId.ToString(CultureInfo.InvariantCulture), OperationsAnalyticsReportService.RoomAvatar, StringComparer.Ordinal);
    }

    internal static FilterDefinition<OperationsAnalyticsJob> Owned(string ownerId) =>
        Builders<OperationsAnalyticsJob>.Filter.Where(job => job.Kind == OperationsAnalyticsAssignment.BUILD_REPORT && job.OwnerId == ownerId);

    private static FilterDefinition<AiAnalysisJob> Linked(string ownerId, string[] ids) =>
        Builders<AiAnalysisJob>.Filter.Where(job => job.Purpose == AiJobPurposes.AUDIENCE_PREFERENCES && job.OwnerId == ownerId &&
            job.OperationsReportId != null && ids.Contains(job.OperationsReportId));

    private static FilterDefinition<AiAnalysisJob> ActiveAiJobs() =>
        Builders<AiAnalysisJob>.Filter.Where(job => job.State == "Queued" || job.State == "Running" || job.State == "AwaitingReply");

    private static bool IsTerminal(string state) => state is "Completed" or "Empty" or "Failed" or "Stale";
}
