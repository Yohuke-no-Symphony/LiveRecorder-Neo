using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsGuardAnalyticsService(IMongoContext context, OperationsAnalyticsIndexStore indexes,
    ILogger<OperationsGuardAnalyticsService> logger) : IDisposable
{
    internal const string OBSERVED = "Observed";
    private const string UNAVAILABLE = "Unavailable";
    private const string NOT_LISTED = "NotListed";
    private const string STALE = "Stale";
    private const int CACHE_ROOM_LIMIT = 1024;
    private static readonly TimeSpan Freshness = TimeSpan.FromHours(48);
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = CACHE_ROOM_LIMIT });
    private readonly SemaphoreSlim loadGate = new(1);

    private IMongoCollection<AudienceGuardSnapshot> Snapshots =>
        context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION);

    private IMongoCollection<AudienceGuardMember> Members =>
        context.Collection<AudienceGuardMember>(AudienceGuardMember.COLLECTION);

    internal static DateTime AsOfUtc(OperationsAnalyticsJob job, OperationsAnalyticsReport report) =>
        (report.ToUtc ?? job.ReportToUtc) is { } to && to < job.CreatedAtUtc ? to : job.CreatedAtUtc;

    internal async Task<OperationsGuardSnapshotReference[]> FreezeAsync(OperationsAnalyticsRoom[] rooms, DateTime createdAtUtc,
        DateTime toUtc, CancellationToken ct)
    {
        var references = new List<OperationsGuardSnapshotReference>(rooms.Length);
        foreach (var room in rooms)
        {
            if (!long.TryParse(room.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var roomId) ||
                !long.TryParse(room.StreamerId, NumberStyles.None, CultureInfo.InvariantCulture, out var streamerUid) || streamerUid <= 0)
            {
                continue;
            }
            var snapshot = await Snapshots.Find(Builders<AudienceGuardSnapshot>.Filter.Ne(row => row.ArchiveDataPurged, true) &
                Builders<AudienceGuardSnapshot>.Filter.Where(row => row.RoomId == roomId && row.StreamerUid == room.StreamerId &&
                    row.State == "Published" && row.PublishedAtUtc != null && row.PublishedAtUtc <= createdAtUtc &&
                    row.FinishedAtUtc != null && row.FinishedAtUtc < toUtc && row.FinishedAtUtc <= createdAtUtc))
                .SortByDescending(row => row.FinishedAtUtc).ThenByDescending(row => row.Id)
                .Project(row => new { row.Id, row.FinishedAtUtc })
                .FirstOrDefaultAsync(ct);
            if (snapshot?.FinishedAtUtc is { } observedAt)
            {
                references.Add(new(room.Id, snapshot.Id, observedAt));
            }
        }
        return references.ToArray();
    }

    internal async Task<OperationsAnalyticsUserDetail> ReadMembershipsAsync(OperationsAnalyticsJob job, OperationsAnalyticsReport report,
        OperationsAnalyticsUserDetail user, CancellationToken ct)
    {
        var asOf = AsOfUtc(job, report);
        var references = job.GuardSnapshots.ToDictionary(reference => reference.RoomId, StringComparer.Ordinal);
        var snapshotIds = references.Values.Select(reference => reference.SnapshotId).ToArray();
        var members = snapshotIds.Length == 0 ? [] :
            await Members.Find(member => member.Uid == user.Uid && snapshotIds.Contains(member.SnapshotId)).ToListAsync(ct);
        var cleared = await ClearedAsync(job, ct);
        var bySnapshot = members.Where(member => !cleared.Contains(member.SnapshotId)).ToDictionary(member => member.SnapshotId, StringComparer.Ordinal);
        var metrics = user.Rooms.ToDictionary(room => room.RoomId, room => room.Metrics, StringComparer.Ordinal);
        var memberships = report.Query.RoomIds.Select(roomId =>
        {
            var snapshot = references.GetValueOrDefault(roomId);
            var totals = metrics.GetValueOrDefault(roomId);
            var member = snapshot is null ? null : bySnapshot.GetValueOrDefault(snapshot.SnapshotId);
            var observation = ObservationStatus(snapshot, asOf, cleared);
            var status = observation == OBSERVED && member is null ? NOT_LISTED : observation;
            return new OperationsGuardMembership(roomId, snapshot?.SnapshotId, snapshot?.ObservedAtUtc, member?.GuardLevel,
                member?.AccompanyDays, status, totals?.GuardCount ?? 0, totals?.GuardAmount ?? 0);
        }).ToArray();
        return user with { GuardMemberships = memberships };
    }

    internal async Task<OperationsGuardRoom[]> ReadRoomsAsync(OperationsAnalyticsJob job, OperationsAnalyticsReport report, CancellationToken ct)
    {
        var cleared = await ClearedAsync(job, ct);
        var key = (job.Id, job.Fingerprint, job.IndexSha256, string.Join(',', cleared.Order(StringComparer.Ordinal)));
        if (cache.TryGetValue<OperationsGuardRoom[]>(key, out var result) && result is not null)
        {
            return result;
        }
        await loadGate.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue<OperationsGuardRoom[]>(key, out result) && result is not null)
            {
                return result;
            }
            result = await BuildRoomsAsync(job, report, cleared, ct);
            if (result.Length <= CACHE_ROOM_LIMIT)
            {
                cache.Set(key, result, new MemoryCacheEntryOptions
                {
                    Size = Math.Max(1, result.Length), SlidingExpiration = TimeSpan.FromMinutes(2),
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10)
                });
            }
            return result;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or OverflowException)
        {
            logger.LogWarning("Operations report {ReportId} guard cohorts could not be read ({ErrorType}).", job.Id, error.GetType().Name);
            throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_UNAVAILABLE, 409);
        }
        finally
        {
            loadGate.Release();
        }
    }

    private async Task<OperationsGuardRoom[]> BuildRoomsAsync(OperationsAnalyticsJob job, OperationsAnalyticsReport report,
        IReadOnlySet<string> cleared, CancellationToken ct)
    {
        var asOf = AsOfUtc(job, report);
        var references = job.GuardSnapshots.ToDictionary(reference => reference.RoomId, StringComparer.Ordinal);
        var activeSnapshots = references.Values.Where(reference => ObservationStatus(reference, asOf, cleared) == OBSERVED)
            .ToDictionary(reference => reference.SnapshotId, reference => reference.RoomId, StringComparer.Ordinal);
        var snapshotIds = activeSnapshots.Keys.ToArray();
        var levels = new Dictionary<(string RoomId, string Uid), int>();
        if (snapshotIds.Length > 0)
        {
            using var cursor = await Members.Find(member => snapshotIds.Contains(member.SnapshotId) && member.GuardLevel != null)
                .Project(member => new { member.SnapshotId, member.Uid, member.GuardLevel }).ToCursorAsync(ct);
            while (await cursor.MoveNextAsync(ct))
            {
                foreach (var member in cursor.Current)
                {
                    if (member.GuardLevel is >= 1 and <= 3)
                    {
                        levels.Add((activeSnapshots[member.SnapshotId], member.Uid), member.GuardLevel.Value);
                    }
                }
            }
        }
        var accumulators = report.Query.RoomIds.ToDictionary(roomId => roomId, roomId =>
        {
            var snapshot = references.GetValueOrDefault(roomId);
            return new OperationsGuardRoomAccumulator(roomId, snapshot, ObservationStatus(snapshot, asOf, cleared));
        }, StringComparer.Ordinal);
        await foreach (var user in OperationsAnalyticsUserShardReader.ReadAsync(indexes.IndexPath(job), report, ct))
        {
            foreach (var room in user.Rooms)
            {
                accumulators[room.RoomId].Add(levels.GetValueOrDefault((room.RoomId, user.Uid)), room.Metrics);
            }
        }
        return report.Query.RoomIds.Select(roomId => accumulators[roomId].Build()).ToArray();
    }

    private async Task<HashSet<string>> ClearedAsync(OperationsAnalyticsJob job, CancellationToken ct)
    {
        var ids = job.GuardSnapshots.Select(row => row.SnapshotId).ToArray();
        if (ids.Length == 0)
        {
            return [];
        }
        var cleared = await Snapshots.Find(row => ids.Contains(row.Id) && row.ArchiveDataPurged)
            .Project(row => row.Id).ToListAsync(ct);
        return cleared.ToHashSet(StringComparer.Ordinal);
    }

    private static string ObservationStatus(OperationsGuardSnapshotReference? snapshot, DateTime asOf, IReadOnlySet<string> cleared)
    {
        if (snapshot is null)
        {
            return UNAVAILABLE;
        }
        if (cleared.Contains(snapshot.SnapshotId))
        {
            return "Purged";
        }
        return asOf - snapshot.ObservedAtUtc > Freshness ? STALE : OBSERVED;
    }

    public void Dispose()
    {
        cache.Dispose();
        loadGate.Dispose();
    }
}
