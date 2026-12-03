using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Library;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>固定运营分析范围，调度索引依赖并提供账号私有的报表读取。</summary>
public sealed class OperationsAnalyticsReportService
{
    private const int PAGE_SIZE = 50;
    private static readonly UpdateDefinitionBuilder<OperationsAnalyticsJob> Updates = Builders<OperationsAnalyticsJob>.Update;
    private readonly IMongoContext context;
    private readonly ISettingsStore settingsStore;
    private readonly OperationsAnalyticsArchiveCatalog archives;
    private readonly OperationsAnalyticsScheduler scheduler;
    private readonly OperationsAnalyticsIndexStore indexes;
    private readonly OperationsAnalyticsUserNames userNames;
    private readonly OperationsGuardAnalyticsService guards;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<OperationsAnalyticsReportService> logger;

    internal OperationsAnalyticsReportService(IMongoContext context, ISettingsStore settingsStore, OperationsAnalyticsArchiveCatalog archives,
        OperationsAnalyticsScheduler scheduler, OperationsAnalyticsIndexStore indexes, OperationsAnalyticsUserNames userNames, TimeProvider timeProvider,
        ILogger<OperationsAnalyticsReportService> logger, OperationsGuardAnalyticsService guards)
    {
        this.context = context;
        this.settingsStore = settingsStore;
        this.archives = archives;
        this.scheduler = scheduler;
        this.indexes = indexes;
        this.userNames = userNames;
        this.timeProvider = timeProvider;
        this.logger = logger;
        this.guards = guards;
    }

    private IMongoCollection<OperationsAnalyticsJob> Jobs => context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);

    /// <summary>返回正在监控或存在归档的房间及服务器日期。</summary>
    public async Task<OperationsAnalyticsRoomsResponse> RoomsAsync(CancellationToken cancellationToken)
    {
        var settings = await settingsStore.GetAsync(cancellationToken);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone);
        var defaults = settings.OperationsAnalyticsDefaults;
        var end = OperationsAnalyticsCalendar.GetOperatingDate(timeProvider.GetUtcNow().UtcDateTime, zone, defaults.Parameters.OperatingDayStartMinute);
        var start = DateOnly.FromDayNumber(Math.Max(1, end.DayNumber - defaults.RecentDays + 1));
        var (rooms, archivedRoomIds) = await ReadRoomsAsync(cancellationToken);
        return new(rooms, settings.TimeZone, start, end) { Defaults = defaults, ArchivedRoomIds = archivedRoomIds };
    }

    /// <summary>创建由分析节点执行的报表请求。</summary>
    public async Task<OperationsAnalyticsReportStatus> CreateAsync(OperationsAnalyticsQuery query, string ownerId, string ownerName,
        CancellationToken cancellationToken, string? requestedJobId = null)
    {
        if (requestedJobId is not null && await Jobs.Find(job => job.Id == requestedJobId && job.OwnerId == ownerId)
                .FirstOrDefaultAsync(cancellationToken) is { } existing)
        {
            return Status(existing, existing.State, existing.Progress);
        }
        var settings = await settingsStore.GetAsync(cancellationToken);
        var normalized = Normalize(query, settings.OperationsAnalyticsDefaults.Parameters);
        var (rooms, archivedRoomIds) = await ReadRoomsAsync(cancellationToken);
        var lookup = rooms.ToDictionary(room => room.Id, StringComparer.Ordinal);
        if (normalized.RoomIds.Any(id => !lookup.ContainsKey(id)))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var range = OperationsAnalyticsCalendar.RangeUtc(normalized, TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone));
        if (range.ToUtc <= range.FromUtc)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var job = new OperationsAnalyticsJob
        {
            Kind = OperationsAnalyticsAssignment.BUILD_REPORT,
            Title = normalized.Uid is { } uid ? "UID " + uid : string.Join(" · ", normalized.RoomIds.Select(id => lookup[id].Name)
                .Where(name => !string.IsNullOrWhiteSpace(name)).Take(3)),
            OwnerId = ownerId,
            OwnerName = ownerName,
            State = "WaitingForIndex",
            Stage = "Queued",
            Priority = 2,
            ReportQuery = normalized,
            ReportTimeZone = settings.TimeZone,
            ReportFromUtc = range.FromUtc,
            ReportToUtc = range.ToUtc,
            ReportRooms = normalized.RoomIds.Select(id => lookup[id]).ToArray(),
            MedalContext = normalized.Uid is null ? new(settings.AudienceMedals.RefreshAfterDays,
                archivedRoomIds.Select(id => lookup[id].StreamerId).Distinct(StringComparer.Ordinal).ToArray()) : null,
            CreatedAtUtc = timeProvider.GetUtcNow().UtcDateTime
        };
        if (requestedJobId is not null)
        {
            job.Id = requestedJobId;
        }
        job.GuardSnapshots = await guards.FreezeAsync(job.ReportRooms, job.CreatedAtUtc, range.ToUtc, cancellationToken);
        try
        {
            await Jobs.InsertOneAsync(job, cancellationToken: cancellationToken);
        }
        catch (MongoWriteException error) when (requestedJobId is not null && error.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            job = await RequireOwnedAsync(requestedJobId, ownerId, cancellationToken);
        }
        return Status(job, job.State, job.Progress);
    }

    internal Task<OperationsAnalyticsQuery?> ReadLastRoomQueryAsync(string ownerId, CancellationToken cancellationToken) =>
        Jobs.Find(job => job.OwnerId == ownerId && job.Kind == OperationsAnalyticsAssignment.BUILD_REPORT &&
                job.State != OperationsAnalyticsHistoryService.DELETED_STATE && job.ReportQuery != null && job.ReportQuery.Uid == null)
            .SortByDescending(job => job.CreatedAtUtc).ThenByDescending(job => job.Id)
            .Project(job => job.ReportQuery).FirstOrDefaultAsync(cancellationToken);

    /// <summary>读取报表进度，按请求允许回顾已发布的旧快照。</summary>
    public async Task<OperationsAnalyticsReportStatus> ReadAsync(string id, string ownerId, CancellationToken cancellationToken,
        bool allowStaleSnapshot = false)
    {
        var job = await RequireOwnedAsync(id, ownerId, cancellationToken);
        if (job.State is "Completed" or "Empty")
        {
            var hasSnapshot = job.State == "Completed" && indexes.HasIndex(job);
            if (!await IsCurrentScopeAsync(job, cancellationToken) || job.State == "Completed" && !hasSnapshot)
            {
                var snapshot = allowStaleSnapshot && hasSnapshot ? await ReadReportAsync(job, cancellationToken) : null;
                return Status(job, "Stale", snapshot is null ? 0 : 1, snapshot);
            }
            if (job.State == "Empty")
            {
                return Status(job, "Empty", 1);
            }
            var report = await ReadReportAsync(job, cancellationToken);
            return Status(job, PublishedStatus(report.Coverage), 1, report);
        }
        var status = job.State;
        if (status is "Queued" or "Running" && !await IsCurrentScopeAsync(job, cancellationToken))
        {
            await MarkStaleAsync(job, cancellationToken);
            return Status(job, "Stale", 0);
        }
        if (status is "WaitingForIndex" or "Queued" && !await HasWorkerAsync(cancellationToken))
        {
            status = "WaitingForWorker";
        }
        return Status(job, status, job.Progress);
    }

    /// <summary>分页读取固定快照中的互斥房间组合。</summary>
    public async Task<OperationsAnalyticsCombinationPage> CombinationsAsync(string id, string ownerId, int page, CancellationToken cancellationToken,
        bool allowStaleSnapshot = false)
    {
        if (page < 1)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var (job, report) = await RequirePublishedAsync(id, ownerId, cancellationToken, allowStaleSnapshot);
        if (report.Query.Uid is not null)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var items = (long)(page - 1) * PAGE_SIZE >= report.CombinationCount ? [] :
            await OperationsAnalyticsReportArtifact.ReadAsync<OperationsAnalyticsCombination[]>(indexes.IndexPath(job),
                "combinations/" + page.ToString(CultureInfo.InvariantCulture) + ".json", cancellationToken) ?? [];
        return new(items, page, PAGE_SIZE, report.CombinationCount);
    }

    /// <summary>精确读取指定 UID 在当前快照内的互动和流水。</summary>
    public async Task<OperationsAnalyticsUserDetail?> LookupAsync(string id, string ownerId, string uid, CancellationToken cancellationToken,
        bool allowStaleSnapshot = false)
    {
        var (job, report) = await RequirePublishedAsync(id, ownerId, cancellationToken, allowStaleSnapshot);
        var user = await ReadUserAsync(job, uid, cancellationToken);
        if (user is null)
        {
            return null;
        }
        var name = job.ReportQuery?.Uid == user.Detail.Uid ? job.ReportUserName :
            (await ResolveUserNamesAsync(job, [user], cancellationToken)).GetValueOrDefault(user.Detail.Uid);
        return await ReadGuardMembershipsAsync(job, report, user.Detail with { UserName = name }, cancellationToken);
    }

    /// <summary>分页读取房间报告中的已冻结大航海付费分组。</summary>
    public async Task<OperationsGuardPage> GuardsAsync(string id, string ownerId, int page, CancellationToken cancellationToken,
        bool allowStaleSnapshot = false)
    {
        if (page < 1)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var (job, report) = await RequirePublishedAsync(id, ownerId, cancellationToken, allowStaleSnapshot);
        if (report.Query.Uid is not null)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var rooms = await ReadGuardRoomsAsync(job, report, cancellationToken);
        var start = (long)(page - 1) * PAGE_SIZE;
        var items = start >= rooms.Length ? [] : rooms.Skip((int)start).Take(PAGE_SIZE).ToArray();
        return new(OperationsGuardAnalyticsService.AsOfUtc(job, report), items, page, PAGE_SIZE, rooms.Length,
            start + PAGE_SIZE < rooms.Length ? page + 1 : null);
    }

    internal Task<OperationsAnalyticsUserDetail> ReadGuardMembershipsAsync(OperationsAnalyticsJob job, OperationsAnalyticsReport report,
        OperationsAnalyticsUserDetail user, CancellationToken ct) => guards.ReadMembershipsAsync(job, report, user, ct);

    internal Task<OperationsGuardRoom[]> ReadGuardRoomsAsync(OperationsAnalyticsJob job, OperationsAnalyticsReport report,
        CancellationToken ct) => guards.ReadRoomsAsync(job, report, ct);

    internal async Task<(OperationsAnalyticsJob Job, OperationsAnalyticsReport Report)> RequirePublishedAsync(
        string id, string ownerId, CancellationToken cancellationToken, bool allowStaleSnapshot = false)
    {
        var job = await RequireOwnedAsync(id, ownerId, cancellationToken);
        if (job.State != "Completed" || !indexes.HasIndex(job))
        {
            throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_UNAVAILABLE, 409);
        }
        if (!allowStaleSnapshot)
        {
            await RequireCurrentScopeAsync(job, cancellationToken);
        }
        return (job, await ReadReportAsync(job, cancellationToken));
    }

    internal async Task RequireVersionAsync(string id, string ownerId, string fingerprint, CancellationToken cancellationToken,
        string? artifactSha256, string? audienceUid, bool verifyArchiveScope = true)
    {
        var job = await RequireOwnedAsync(id, ownerId, cancellationToken);
        if (job.State != "Completed" || job.Fingerprint != fingerprint ||
            artifactSha256 is not null && job.IndexSha256 != artifactSha256 || !indexes.HasIndex(job) ||
            job.ReportQuery?.Uid is { } subject && audienceUid != subject)
        {
            throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_STALE, 409);
        }
        if (verifyArchiveScope)
        {
            await RequireCurrentScopeAsync(job, cancellationToken);
        }
    }

    internal async Task<OperationsAnalyticsUserArtifact?> ReadUserAsync(OperationsAnalyticsJob job, string uid,
        CancellationToken cancellationToken)
    {
        var key = OperationsAnalyticsParametersPolicy.NormalizeUid(uid);
        if (job.ReportQuery?.Uid is { } subject && key != subject)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var users = await OperationsAnalyticsReportArtifact.ReadUsersAsync(indexes.IndexPath(job), [key], cancellationToken);
        return users.FirstOrDefault();
    }

    internal async Task<IReadOnlyDictionary<string, string>> ReadUserNamesAsync(OperationsAnalyticsJob job,
        IReadOnlyCollection<string> uids, CancellationToken cancellationToken)
    {
        try
        {
            var users = await OperationsAnalyticsReportArtifact.ReadUsersAsync(indexes.IndexPath(job), uids, cancellationToken);
            return await ResolveUserNamesAsync(job, users, cancellationToken);
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException)
        {
            logger.LogDebug("Operations report {ReportId} user buckets could not be read ({ErrorType}).", job.Id, error.GetType().Name);
            return new Dictionary<string, string>();
        }
    }

    internal async Task<IReadOnlyDictionary<string, string>> ResolveUserNamesAsync(OperationsAnalyticsJob job,
        IReadOnlyCollection<OperationsAnalyticsUserArtifact> users, CancellationToken cancellationToken,
        OperationsAnalyticsReportInput? input = null)
    {
        try
        {
            input ??= await ReadInputAsync(job, cancellationToken);
            return await userNames.ReadAsync(input, users, cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException
            or InfrastructureException or MongoException)
        {
            logger.LogDebug("Operations report {ReportId} archived user names could not be read ({ErrorType}).", job.Id, error.GetType().Name);
            return new Dictionary<string, string>();
        }
    }

    internal async Task<OperationsAnalyticsReportInput> ReadInputAsync(OperationsAnalyticsJob job, CancellationToken cancellationToken)
    {
        var path = indexes.ReportInputPath(job);
        if (!File.Exists(path))
        {
            throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_UNAVAILABLE, 409);
        }
        await using var stream = File.OpenRead(path);
        var input = await JsonSerializer.DeserializeAsync<OperationsAnalyticsReportInput>(stream, JsonFiles.Options, cancellationToken);
        return input?.Query is { } query && input.ReportId == job.Id && input.Fingerprint == job.Fingerprint &&
            query.Uid == job.ReportQuery?.Uid ? input :
            throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_UNAVAILABLE, 409);
    }

    internal async Task<string[]> ReadMedalAudienceAsync(string id, string ownerId, CancellationToken ct,
        bool allowStaleSnapshot = true)
    {
        var (job, report) = await RequirePublishedAsync(id, ownerId, ct, allowStaleSnapshot);
        if (report.Query.Uid is not null)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var users = await OperationsAnalyticsRankingService.ReadUsersAsync(indexes.IndexPath(job), report, ct);
        return users.Select(user => user.Uid).ToArray();
    }

    internal async Task RequireCurrentScopeAsync(OperationsAnalyticsJob job, CancellationToken cancellationToken)
    {
        if (!await IsCurrentScopeAsync(job, cancellationToken))
        {
            await MarkStaleAsync(job, cancellationToken);
            throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_STALE, 409);
        }
    }

    private async Task MarkStaleAsync(OperationsAnalyticsJob job, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        job.Stages = OperationsAnalyticsStages.Close(job.Stages, "Interrupted", now);
        await Jobs.UpdateOneAsync(value => value.Id == job.Id && value.Fingerprint == job.Fingerprint && value.Attempt == job.Attempt &&
            (value.State == "Queued" || value.State == "Running"),
            Updates.Set(value => value.State, "Stale").Set(value => value.LeaseUntilUtc, null)
                .Set(value => value.LeaseTokenHash, null).Set(value => value.FinishedAtUtc, now).Set(value => value.Stages, job.Stages),
            cancellationToken: cancellationToken);
    }

    internal async Task PreparePendingAsync(CancellationToken cancellationToken)
    {
        var pending = await Jobs.Find(value => value.Kind == OperationsAnalyticsAssignment.BUILD_REPORT && value.State == "WaitingForIndex")
            .SortBy(value => value.LastProgressAtUtc).ThenBy(value => value.CreatedAtUtc).Limit(12).ToListAsync(cancellationToken);
        foreach (var job in pending)
        {
            try
            {
                await PrepareAsync(job, cancellationToken);
            }
            catch (Exception error) when (error is IOException or InfrastructureException or UnauthorizedAccessException)
            {
                logger.LogWarning("Operations report {ReportId} could not be prepared ({ErrorType}).", job.Id, error.GetType().Name);
                await Jobs.UpdateOneAsync(value => value.Id == job.Id && value.State == "WaitingForIndex",
                    Updates.Set(value => value.State, "Failed").Set(value => value.ErrorCode, nameof(MessageCode.OPERATIONS_ANALYTICS_REPORT_UNAVAILABLE))
                        .Set(value => value.FinishedAtUtc, timeProvider.GetUtcNow().UtcDateTime), cancellationToken: cancellationToken);
            }
        }
    }

    private async Task PrepareAsync(OperationsAnalyticsJob job, CancellationToken cancellationToken)
    {
        await using var guard = await indexes.LockAsync(job.Id, cancellationToken);
        if (!await Jobs.Find(value => value.Id == job.Id && value.State == "WaitingForIndex").AnyAsync(cancellationToken))
        {
            return;
        }
        var settings = await settingsStore.GetAsync(cancellationToken);
        if (settings.TimeZone != job.ReportTimeZone || job.ReportQuery is null)
        {
            await Jobs.UpdateOneAsync(value => value.Id == job.Id && value.State == "WaitingForIndex",
                Updates.Set(value => value.State, "Stale").Set(value => value.FinishedAtUtc, timeProvider.GetUtcNow().UtcDateTime),
                cancellationToken: cancellationToken);
            return;
        }
        var range = ReportRange(job, settings);
        var scope = await archives.FindScopeAsync(job.ReportQuery, settings, cancellationToken, range);
        var indexJobs = await LoadIndexJobsAsync(scope, cancellationToken);
        var sources = new List<OperationsAnalyticsReportSource>();
        var missing = 0;
        var failed = 0;
        var reconciled = 0;
        foreach (var archive in scope.OrderBy(archive => archive.Input.StartedAtUtc).ThenBy(archive => archive.Input.SessionId, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!archive.Input.Sources.Any(source => source.IsAvailable))
            {
                missing++;
                continue;
            }
            indexJobs.TryGetValue(archive.Input.SessionId, out var index);
            if (reconciled < 32 && (index is null || index.Fingerprint != archive.Input.Fingerprint ||
                index.State == "Queued" && index.Priority == 0 || index.State == "Completed" && !indexes.HasIndex(index)))
            {
                index = await scheduler.ReconcileIndexAsync(archive.Input.SessionId, prioritize: true, cancellationToken);
                reconciled++;
            }
            if (index?.Fingerprint != archive.Input.Fingerprint)
            {
                continue;
            }
            if (index.State == "Failed")
            {
                failed++;
            }
            if (index.State == "Completed" && index.IndexSha256 is { } sha && indexes.HasIndex(index))
            {
                sources.Add(new()
                {
                    Id = sources.Count.ToString(CultureInfo.InvariantCulture),
                    SessionId = archive.Input.SessionId,
                    Fingerprint = index.Fingerprint,
                    Sha256 = sha,
                    Length = index.IndexLength,
                    StartedAtUtc = archive.Input.StartedAtUtc
                });
            }
        }
        var coverage = new OperationsAnalyticsCoverage
        {
            SelectedSessions = scope.Count, IndexedSessions = sources.Count, MissingSessions = missing, FailedSessions = failed,
            PendingSessions = scope.Count - sources.Count - missing - failed
        };
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var pending = Builders<OperationsAnalyticsJob>.Filter.Where(value => value.Id == job.Id && value.State == "WaitingForIndex");
        if (coverage.PendingSessions > 0)
        {
            await Jobs.UpdateOneAsync(pending, Updates.Set(value => value.ReportCoverage, coverage).Set(value => value.LastProgressAtUtc, now),
                cancellationToken: cancellationToken);
            return;
        }

        var scopeFingerprint = ScopeFingerprint(scope);
        var fingerprint = Hash(new { scopeFingerprint, Query = job.ReportQuery, job.ReportTimeZone, job.ReportRooms,
            range.FromUtc, range.ToUtc, job.CreatedAtUtc, Sources = sources });
        var input = new OperationsAnalyticsReportInput
        {
            ReportId = job.Id, Fingerprint = fingerprint, TimeZone = settings.TimeZone, Query = job.ReportQuery, Rooms = job.ReportRooms,
            FromUtc = range.FromUtc, ToUtc = range.ToUtc, AsOfUtc = job.CreatedAtUtc,
            Coverage = coverage, Sources = sources.ToArray()
        };
        await JsonFiles.WriteAsync(indexes.ReportInputPath(job), input, cancellationToken);
        var next = sources.Count > 0 ? "Queued" : failed > 0 ? "Failed" : "Empty";
        await Jobs.UpdateOneAsync(pending, Updates.Set(value => value.State, next).Set(value => value.Stage, next == "Queued" ? "WaitingForWorker" : "Completed")
            .Set(value => value.ReportScopeFingerprint, scopeFingerprint).Set(value => value.Fingerprint, fingerprint)
            .Set(value => value.ReportCoverage, coverage).Set(value => value.LastProgressAtUtc, now)
            .Set(value => value.FinishedAtUtc, next == "Queued" ? null : now)
            .Set(value => value.ErrorCode, next == "Failed" ? nameof(MessageCode.OPERATIONS_ANALYTICS_REPORT_UNAVAILABLE) : null),
            cancellationToken: cancellationToken);
    }

    private async Task<Dictionary<string, OperationsAnalyticsJob>> LoadIndexJobsAsync(IReadOnlyList<OperationsAnalyticsArchive> scope,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, OperationsAnalyticsJob>(StringComparer.Ordinal);
        foreach (var batch in scope.Select(archive => archive.Input.SessionId).Chunk(256))
        {
            var entries = await Jobs.Find(value => batch.Contains(value.Id) && value.Kind != OperationsAnalyticsAssignment.BUILD_REPORT)
                .ToListAsync(cancellationToken);
            foreach (var entry in entries)
            {
                result.Add(entry.Id, entry);
            }
        }
        return result;
    }

    private async Task<bool> IsCurrentScopeAsync(OperationsAnalyticsJob job, CancellationToken cancellationToken)
    {
        var settings = await settingsStore.GetAsync(cancellationToken);
        if (settings.TimeZone != job.ReportTimeZone || job.ReportQuery is null)
        {
            return false;
        }
        var scope = await archives.FindScopeAsync(job.ReportQuery, settings, cancellationToken, ReportRange(job, settings));
        return ScopeFingerprint(scope) == job.ReportScopeFingerprint;
    }

    private static (DateTime FromUtc, DateTime ToUtc) ReportRange(OperationsAnalyticsJob job, ServerSettings settings) =>
        job.ReportFromUtc is { } from && job.ReportToUtc is { } to ? (from, to)
            : OperationsAnalyticsCalendar.RangeUtc(job.ReportQuery!, TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone));

    internal async Task<(IReadOnlyList<OperationsAnalyticsRoom> Rooms, IReadOnlyList<string> ArchivedRoomIds)> ReadRoomsAsync(
        CancellationToken cancellationToken, DateTime? archivedAsOfUtc = null)
    {
        var roomFilter = SessionArchiveService.Visible & Builders<BroadcastSession>.Filter.Where(session =>
            session.EndedAtUtc != null && session.RoomId > 0);
        if (archivedAsOfUtc is { } cutoff)
        {
            roomFilter &= Builders<BroadcastSession>.Filter.Lte(session => session.EndedAtUtc, cutoff);
        }
        using var cursor = await context.Collection<BroadcastSession>("sessions").DistinctAsync(session => session.RoomId, roomFilter,
            cancellationToken: cancellationToken);
        var archivedRoomIds = (await cursor.ToListAsync(cancellationToken)).ToHashSet();
        var streamers = await context.Collection<Streamer>("streamers").Find(value => value.RoomId > 0)
            .SortBy(value => value.Id).ToListAsync(cancellationToken);
        var rooms = streamers.Where(streamer => streamer.IsMonitored || archivedRoomIds.Contains(streamer.RoomId))
            .DistinctBy(streamer => streamer.RoomId).ToDictionary(streamer => streamer.RoomId, streamer => new OperationsAnalyticsRoom
            {
                Id = streamer.RoomId.ToString(CultureInfo.InvariantCulture), Name = streamer.Name, AvatarUrl = RoomAvatar(streamer),
                StreamerId = streamer.Uid > 0 ? streamer.Uid.ToString(CultureInfo.InvariantCulture) : "streamer:" + streamer.Id
            });
        foreach (var roomId in archivedRoomIds.Where(id => !rooms.ContainsKey(id)))
        {
            var id = roomId.ToString(CultureInfo.InvariantCulture);
            rooms.Add(roomId, new() { Id = id, StreamerId = "room:" + id });
        }
        return (rooms.Values.OrderBy(room => room.Name, StringComparer.OrdinalIgnoreCase).ThenBy(room => room.Id).ToArray(),
            archivedRoomIds.Order().Select(id => rooms[id].Id).ToArray());
    }

    internal async Task<OperationsAnalyticsJob> RequireOwnedAsync(string id, string ownerId, CancellationToken cancellationToken) =>
        await Jobs.Find(value => value.Id == id && value.Kind == OperationsAnalyticsAssignment.BUILD_REPORT && value.OwnerId == ownerId
                && value.State != OperationsAnalyticsHistoryService.DELETED_STATE)
            .FirstOrDefaultAsync(cancellationToken) ?? throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_NOT_FOUND, 404);

    internal Task<FileStream> LockAsync(string id, CancellationToken cancellationToken) => indexes.LockAsync(id, cancellationToken);

    internal static string? RoomAvatar(Streamer streamer) => string.IsNullOrWhiteSpace(streamer.AvatarUrl) &&
        string.IsNullOrWhiteSpace(streamer.AvatarRelativePath) ? null : "/api/streamers/" + Uri.EscapeDataString(streamer.Id) + "/avatar";

    internal static string PublishedStatus(OperationsAnalyticsCoverage coverage) =>
        OperationsAnalyticsHistoryFilters.IsPartial(coverage) ? "Partial" : "Completed";

    private static OperationsAnalyticsReportStatus Status(OperationsAnalyticsJob job, string status, double progress,
        OperationsAnalyticsReport? report = null) =>
        new(job.Id, status, progress, report?.Coverage ?? job.ReportCoverage, report, job.ErrorCode, job.ReportQuery, job.ReportRooms)
        {
            Stages = OperationsAnalyticsStages.Public(job)
        };

    private async Task<OperationsAnalyticsReport> ReadReportAsync(OperationsAnalyticsJob job, CancellationToken cancellationToken)
    {
        try
        {
            var report = await OperationsAnalyticsReportArtifact.ReadAsync<OperationsAnalyticsReport>(
                indexes.IndexPath(job), "summary.json", cancellationToken);
            if (report?.Query is { } query && report.ReportId == job.Id && report.Fingerprint == job.Fingerprint &&
                query.Uid == job.ReportQuery?.Uid)
            {
                return report;
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException)
        {
            logger.LogWarning("Operations report {ReportId} could not be read ({ErrorType}).", job.Id, error.GetType().Name);
        }
        throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_UNAVAILABLE, 409);
    }

    private Task<bool> HasWorkerAsync(CancellationToken cancellationToken)
    {
        var seenAfter = timeProvider.GetUtcNow().UtcDateTime.AddSeconds(-30);
        return context.Collection<TranscodeWorker>("transcodeWorkers").Find(worker => worker.Kind == "Analytics" && worker.Enabled &&
            worker.Capabilities.AnalyticsExecutionVersion >= OperationsAnalyticsAssignment.EXECUTION_VERSION &&
            worker.LastSeenAtUtc >= seenAfter && worker.ConfigurationError == null &&
            worker.AppliedConfigurationRevision == worker.ConfigurationRevision && worker.Configuration.TempDirectory != "")
            .AnyAsync(cancellationToken);
    }

    internal static OperationsAnalyticsQuery Normalize(OperationsAnalyticsQuery query, OperationsAnalyticsParameters defaults)
    {
        if (query.StartDate == default || query.EndDate == DateOnly.MaxValue || query.EndDate < query.StartDate)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var rooms = OperationsAnalyticsParametersPolicy.NormalizeRooms(query.RoomIds);
        var parameters = OperationsAnalyticsParametersPolicy.Normalize(query.Parameters ?? defaults);
        var uid = query.Uid is null ? null : OperationsAnalyticsParametersPolicy.NormalizeUid(query.Uid);
        if (parameters.InitialRanking.RoomId is { } roomId && !rooms.Contains(roomId, StringComparer.Ordinal))
        {
            if (query.Parameters is not null)
            {
                throw new InfrastructureException(MessageCode.REQUEST_INVALID);
            }
            parameters = parameters with { InitialRanking = parameters.InitialRanking with { RoomId = null } };
        }
        return query with { RoomIds = rooms, Parameters = parameters, Uid = uid };
    }

    private static string ScopeFingerprint(IReadOnlyList<OperationsAnalyticsArchive> scope) =>
        Hash(scope.Select(archive => new { archive.Input.SessionId, archive.Input.Fingerprint }));

    private static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, JsonFiles.Options)));
}
