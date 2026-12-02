using System.Text.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>依据报表归属、冻结时间及历史勋章墙生成可复查的观众统计。</summary>
public sealed class OperationsMedalAnalyticsService
{
    private readonly OperationsAnalyticsReportService reports;
    private readonly OperationsAnalyticsIndexStore indexes;
    private readonly AudienceMedalStore snapshots;
    private readonly AudienceMedalCollectionService collection;

    internal OperationsMedalAnalyticsService(OperationsAnalyticsReportService reports, OperationsAnalyticsIndexStore indexes,
        AudienceMedalStore snapshots, AudienceMedalCollectionService collection)
    {
        this.reports = reports;
        this.indexes = indexes;
        this.snapshots = snapshots;
        this.collection = collection;
    }

    /// <summary>读取房间报告首次冻结的粉丝牌结果及覆盖信息。</summary>
    public async Task<OperationsMedalInsights> ReadAsync(string id, string ownerId, CancellationToken cancellationToken,
        bool allowStaleSnapshot = false)
    {
        var (job, report) = await RequireRoomReportAsync(id, ownerId, allowStaleSnapshot, cancellationToken);
        await using var guard = await indexes.LockAsync(id, cancellationToken);
        await reports.RequireVersionAsync(id, ownerId, job.Fingerprint, cancellationToken, job.IndexSha256, null,
            verifyArchiveScope: false);
        var path = Path.ChangeExtension(indexes.IndexPath(job), ".medals.json");
        try
        {
            if (File.Exists(path))
            {
                await using var file = File.OpenRead(path);
                var published = await JsonSerializer.DeserializeAsync<OperationsMedalReportArtifact>(file, JsonFiles.Options, cancellationToken);
                if (published is not null && published.Fingerprint == job.Fingerprint && published.SourceSha256 == job.IndexSha256)
                {
                    return published.Insights;
                }
            }
            var artifact = await BuildAsync(job, report, cancellationToken);
            await JsonFiles.WriteAsync(path, artifact, cancellationToken);
            return artifact.Insights;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or OverflowException)
        {
            throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_UNAVAILABLE, 409);
        }
    }

    /// <summary>将报表内未取得快照或快照已过期的观众交给共享队列采集。</summary>
    public async Task<AudienceMedalJob> QueueAsync(string id, string ownerId, CancellationToken cancellationToken,
        bool allowStaleSnapshot = false)
    {
        var users = await reports.ReadMedalAudienceAsync(id, ownerId, cancellationToken, allowStaleSnapshot);
        var job = await collection.QueueReportAsync(id, ownerId, users, null, cancellationToken);
        await collection.RefreshWaitingAsync([job], cancellationToken);
        return job;
    }

    /// <summary>读取当前报表内最近一次勋章墙采集的进度。</summary>
    public async Task<AudienceMedalJob?> StatusAsync(string id, string ownerId, CancellationToken cancellationToken,
        bool allowStaleSnapshot = false)
    {
        await RequireRoomReportAsync(id, ownerId, allowStaleSnapshot, cancellationToken);
        return await collection.StatusForReportAsync(id, ownerId, cancellationToken);
    }

    private async Task<(OperationsAnalyticsJob, OperationsAnalyticsReport)> RequireRoomReportAsync(string id, string ownerId,
        bool allowStaleSnapshot, CancellationToken ct)
    {
        var (job, report) = await reports.RequirePublishedAsync(id, ownerId, ct, allowStaleSnapshot);
        if (report.Query.Uid is not null)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        return (job, report);
    }

    private async Task<OperationsMedalReportArtifact> BuildAsync(OperationsAnalyticsJob job, OperationsAnalyticsReport report,
        CancellationToken ct)
    {
        var cutoff = Cutoff(job, report);
        var context = job.MedalContext ?? await LegacyContextAsync(job.CreatedAtUtc, ct);
        var aggregate = new OperationsMedalAggregation(cutoff, context.RefreshAfterDays,
            job.ReportRooms.ToDictionary(room => room.Id, room => room.StreamerId, StringComparer.Ordinal),
            context.ArchivedStreamerUids.ToHashSet(StringComparer.Ordinal));
        var users = await OperationsAnalyticsRankingService.ReadUsersAsync(indexes.IndexPath(job), report, ct);
        var references = new List<string>(users.Count);
        foreach (var batch in users.Chunk(128))
        {
            var observations = await snapshots.LatestAsync(batch.Select(user => user.Uid).ToArray(), cutoff, ct);
            foreach (var user in batch)
            {
                var snapshot = observations.GetValueOrDefault(user.Uid);
                if (snapshot is not null)
                {
                    references.Add(snapshot.Id);
                }
                aggregate.Add(user, snapshot);
            }
        }
        return new(job.Fingerprint, job.IndexSha256!, context.RefreshAfterDays, references.ToArray(), aggregate.Build());
    }

    internal static DateTime Cutoff(OperationsAnalyticsJob job, OperationsAnalyticsReport report)
    {
        var exclusiveEnd = report.ToUtc ?? job.ReportToUtc ??
            OperationsAnalyticsCalendar.RangeUtc(report.Query, TimeZoneInfo.FindSystemTimeZoneById(report.TimeZone)).ToUtc;
        return job.CreatedAtUtc < exclusiveEnd ? job.CreatedAtUtc : exclusiveEnd.AddMilliseconds(-1);
    }

    private async Task<OperationsMedalReportContext> LegacyContextAsync(DateTime createdAt, CancellationToken ct)
    {
        var (rooms, archived) = await reports.ReadRoomsAsync(ct, createdAt);
        var archivedRoomIds = archived.ToHashSet(StringComparer.Ordinal);
        return new(new AudienceMedalSettings().RefreshAfterDays,
            rooms.Where(room => archivedRoomIds.Contains(room.Id)).Select(room => room.StreamerId).ToArray());
    }
}
