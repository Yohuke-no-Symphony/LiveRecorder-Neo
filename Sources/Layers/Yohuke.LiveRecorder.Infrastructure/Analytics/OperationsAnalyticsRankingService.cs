using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>从账号私有的报表快照按需建立用户排行和分位数。</summary>
public sealed class OperationsAnalyticsRankingService : IDisposable
{
    private const long CACHE_LIMIT_BYTES = 64 * 1024 * 1024;
    private readonly OperationsAnalyticsReportService reports;
    private readonly OperationsAnalyticsIndexStore indexes;
    private readonly ILogger<OperationsAnalyticsRankingService> logger;
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = CACHE_LIMIT_BYTES });
    private readonly SemaphoreSlim loadGate = new(1, 1);

    internal OperationsAnalyticsRankingService(OperationsAnalyticsReportService reports, OperationsAnalyticsIndexStore indexes,
        ILogger<OperationsAnalyticsRankingService> logger)
    {
        this.reports = reports;
        this.indexes = indexes;
        this.logger = logger;
    }

    /// <summary>校验报表归属和版本后，返回排行筛选结果以及整体分位数。</summary>
    public async Task<OperationsAnalyticsRankingPage> ReadAsync(string id, string ownerId, OperationsAnalyticsRankingQuery query,
        CancellationToken cancellationToken, bool allowStaleSnapshot = false)
    {
        if (!OperationsAnalyticsParametersPolicy.IsValidRanking(query))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }

        var (job, report) = await reports.RequirePublishedAsync(id, ownerId, cancellationToken, allowStaleSnapshot);
        if (report.Query.Uid is not null || query.RoomId is not null && !report.Query.RoomIds.Contains(query.RoomId, StringComparer.Ordinal))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }

        var rankings = await GetRankingsAsync(job, report, cancellationToken);
        var page = rankings.ReadPage(query, cancellationToken);
        if (page.Items.Length == 0)
        {
            return page;
        }
        var names = await reports.ReadUserNamesAsync(job, page.Items.Select(item => item.Uid).ToArray(), cancellationToken);
        return page with { Items = page.Items.Select(item => item with { UserName = names.GetValueOrDefault(item.Uid) }).ToArray() };
    }

    /// <summary>在发起人的固定直播间报表内汇总多房用户群体的房间份额。</summary>
    public async Task<OperationsAnalyticsMultiRoomShares> ReadMultiRoomSharesAsync(string id, string ownerId,
        OperationsAnalyticsMultiRoomSharesQuery query, CancellationToken cancellationToken, bool allowStaleSnapshot = false)
    {
        if (query.RequiredRoomIds is null || query.MinRooms < 2 || query.MaxRooms < query.MinRooms ||
            query.MinRevenue < 0 || query.MinInteractions < 0)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }

        var (job, report) = await reports.RequirePublishedAsync(id, ownerId, cancellationToken, allowStaleSnapshot);
        var requiredRoomIds = query.RequiredRoomIds.Count == 0 ? [] : OperationsAnalyticsParametersPolicy.NormalizeRooms(query.RequiredRoomIds);
        if (report.Query.Uid is not null || requiredRoomIds.Except(report.Query.RoomIds, StringComparer.Ordinal).Any())
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }

        var rankings = await GetRankingsAsync(job, report, cancellationToken);
        return rankings.ReadMultiRoomShares(query with { RequiredRoomIds = requiredRoomIds }, report.Query.RoomIds, cancellationToken);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        cache.Dispose();
        loadGate.Dispose();
    }

    private async Task<OperationsAnalyticsRankings> GetRankingsAsync(OperationsAnalyticsJob job, OperationsAnalyticsReport report,
        CancellationToken cancellationToken)
    {
        var key = (job.OwnerId, job.Id, job.Fingerprint, job.IndexSha256);
        if (cache.TryGetValue<OperationsAnalyticsRankings>(key, out var cached) && cached is not null)
        {
            return cached;
        }

        await loadGate.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue<OperationsAnalyticsRankings>(key, out cached) && cached is not null)
            {
                return cached;
            }

            var users = await ReadUsersAsync(indexes.IndexPath(job), report, cancellationToken);
            var rankings = new OperationsAnalyticsRankings(users, cancellationToken,
                report.Query.Parameters?.PayingRoomCountLimit ?? OperationsAnalyticsParameters.DEFAULT_PAYING_ROOM_COUNT_LIMIT);
            if (rankings.EstimatedBytes <= CACHE_LIMIT_BYTES)
            {
                cache.Set(key, rankings, new MemoryCacheEntryOptions
                {
                    Size = rankings.EstimatedBytes,
                    SlidingExpiration = TimeSpan.FromMinutes(2),
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10)
                });
            }
            return rankings;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or OverflowException)
        {
            logger.LogWarning("Operations report {ReportId} rankings could not be read ({ErrorType}).", job.Id, error.GetType().Name);
            throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_UNAVAILABLE, 409);
        }
        finally
        {
            loadGate.Release();
        }
    }

    internal static async Task<List<OperationsAnalyticsRankingItem>> ReadUsersAsync(string path, OperationsAnalyticsReport report,
        CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, true);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var roomIds = report.Query.RoomIds.ToHashSet(StringComparer.Ordinal);
        var users = new List<OperationsAnalyticsRankingItem>();
        var knownUids = new HashSet<long>();
        foreach (var entry in archive.Entries.Where(entry => entry.FullName.StartsWith("users/", StringComparison.Ordinal) &&
                     entry.FullName.EndsWith(".json", StringComparison.Ordinal)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var content = entry.Open();
            await foreach (var artifact in JsonSerializer.DeserializeAsyncEnumerable<OperationsAnalyticsUserArtifact>(content,
                               WorkerProtocol.JsonOptions, cancellationToken: cancellationToken))
            {
                if (artifact?.Detail is not { Rooms.Length: > 0, Metrics: not null } user ||
                    !long.TryParse(user.Uid, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) || uid <= 0 ||
                    uid.ToString(CultureInfo.InvariantCulture) != user.Uid || !knownUids.Add(uid) ||
                    user.Rooms.Any(room => room is null || room.Metrics is null || !roomIds.Contains(room.RoomId)))
                {
                    throw new InvalidDataException("The report contains an invalid user ranking input.");
                }
                users.Add(OperationsAnalyticsRankings.ProjectUser(user, report.Totals.ObservedAmount));
            }
        }
        if (users.Count != report.Totals.InteractionUsers)
        {
            throw new InvalidDataException("The report user bucket count does not match the published summary.");
        }
        return users;
    }
}
