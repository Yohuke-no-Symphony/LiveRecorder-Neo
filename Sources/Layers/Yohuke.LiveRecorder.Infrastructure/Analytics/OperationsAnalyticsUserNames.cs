using System.Globalization;
using Microsoft.Extensions.Caching.Memory;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsUserNames(OperationsAnalyticsArchiveCatalog archives, ISettingsStore settingsStore,
    EventArchiveReader events) : IDisposable
{
    private const double OFFSET_TOLERANCE_MS = 0.001;
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 8192 });

    internal async Task<IReadOnlyDictionary<string, string>> ReadAsync(OperationsAnalyticsReportInput input,
        IReadOnlyCollection<OperationsAnalyticsUserArtifact> users, CancellationToken cancellationToken)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var pending = new List<OperationsAnalyticsUserArtifact>();
        foreach (var user in users)
        {
            var uid = user.Detail.Uid;
            if (cache.TryGetValue<string>((input.ReportId, input.Fingerprint, uid), out var name))
            {
                if (name is not null)
                {
                    names[uid] = name;
                }
            }
            else
            {
                pending.Add(user);
            }
        }
        if (pending.Count == 0)
        {
            return names;
        }

        var settings = await settingsStore.GetAsync(cancellationToken);
        if (settings.TimeZone == input.TimeZone)
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(input.TimeZone);
            var versions = input.Sources.ToDictionary(source => source.SessionId, source => source.Fingerprint, StringComparer.Ordinal);
            var rooms = pending.SelectMany(user => user.Detail.Rooms.Select(room => (User: user, Room: room)))
                .ToLookup(value => value.Room.RoomId, StringComparer.Ordinal);
            var scope = await archives.FindScopeAsync(input.Query, settings, cancellationToken);
            foreach (var archive in scope.OrderByDescending(archive => archive.Input.StartedAtUtc))
            {
                if (names.Count == users.Count)
                {
                    break;
                }
                var sourceInput = archive.Input;
                var roomId = sourceInput.RoomId.ToString(CultureInfo.InvariantCulture);
                if (!rooms.Contains(roomId) || !versions.TryGetValue(sourceInput.SessionId, out var version) || version != sourceInput.Fingerprint)
                {
                    continue;
                }
                foreach (var source in sourceInput.Sources.Where(source => source.IsAvailable))
                {
                    var offsets = new Dictionary<string, double[]>(StringComparer.Ordinal);
                    foreach (var (user, room) in rooms[roomId])
                    {
                        if (names.ContainsKey(user.Detail.Uid))
                        {
                            continue;
                        }
                        var hints = Offsets(input.Query, zone, sourceInput, source, user, room);
                        if (hints.Length > 0)
                        {
                            offsets[user.Detail.Uid] = hints;
                        }
                    }
                    if (offsets.Count > 0 && archive.SourcePaths.TryGetValue(source.Id, out var path))
                    {
                        await ReadSourceAsync(path, source, sourceInput.DurationMs, offsets, names, cancellationToken);
                    }
                }
            }
        }

        foreach (var user in pending)
        {
            var uid = user.Detail.Uid;
            var name = names.GetValueOrDefault(uid);
            cache.Set((input.ReportId, input.Fingerprint, uid), name, new MemoryCacheEntryOptions
            {
                Size = 1,
                AbsoluteExpirationRelativeToNow = name is null ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(10)
            });
        }
        return names;
    }

    /// <inheritdoc />
    public void Dispose() => cache.Dispose();

    private static double[] Offsets(OperationsAnalyticsQuery query, TimeZoneInfo zone, OperationsAnalyticsInput input,
        OperationsAnalyticsSource source, OperationsAnalyticsUserArtifact user, OperationsAnalyticsUserRoom room)
    {
        var start = DateTime.SpecifyKind(input.StartedAtUtc, DateTimeKind.Utc);
        var from = Math.Max(source.FromMs, Math.Max(0, -source.OffsetMs));
        var to = Math.Min(source.ToMs ?? double.MaxValue, input.DurationMs - source.OffsetMs);
        var samples = user.Evidence.Where(reference => reference.SessionId == input.SessionId && reference.Fingerprint == input.Fingerprint &&
                reference.RoomId == room.RoomId && reference.UserId == user.Detail.Uid && reference.Sample?.SourceId == source.Id)
            .Select(reference => (DateTime?)reference.Sample.OccurredAtUtc);
        return samples.Prepend(room.FirstInteractionAtUtc).Prepend(room.FirstRevenueAtUtc).OfType<DateTime>()
            .Where(time =>
            {
                var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(time, DateTimeKind.Utc), zone));
                return date >= query.StartDate && date <= query.EndDate;
            }).Select(time => (time - start).TotalMilliseconds - source.OffsetMs)
            .Where(offset => offset >= from - OFFSET_TOLERANCE_MS && offset < to + OFFSET_TOLERANCE_MS).Distinct().ToArray();
    }

    private async Task ReadSourceAsync(string path, OperationsAnalyticsSource source, double durationMs, Dictionary<string, double[]> offsets,
        Dictionary<string, string> names, CancellationToken cancellationToken)
    {
        await using var snapshot = await events.OpenSnapshotAsync(Path.GetDirectoryName(path)!, cancellationToken);
        if (snapshot is null || snapshot.Stream.Length != source.Length)
        {
            return;
        }
        var times = offsets.Values.SelectMany(value => value).Order().ToArray();
        var from = Math.Max(source.FromMs, Math.Max(0, -source.OffsetMs));
        var to = Math.Min(source.ToMs ?? double.MaxValue, durationMs - source.OffsetMs);
        foreach (var block in snapshot.Blocks.Reverse())
        {
            var index = Array.BinarySearch(times, block.MinMs - OFFSET_TOLERANCE_MS);
            index = index < 0 ? ~index : index;
            if (index == times.Length || times[index] > block.MaxMs + OFFSET_TOLERANCE_MS)
            {
                continue;
            }
            await foreach (var item in EventArchiveReader.ReadBlockAsync(snapshot, block, cancellationToken))
            {
                if (item.OffsetMs < from || item.OffsetMs >= to ||
                    item.Kind is not ("Danmu" or "Gift" or "SuperChat" or "Guard" or "RedPocket") || string.IsNullOrWhiteSpace(item.UserName) ||
                    !long.TryParse(item.UserId, NumberStyles.None, CultureInfo.InvariantCulture, out var userId))
                {
                    continue;
                }
                var uid = userId.ToString(CultureInfo.InvariantCulture);
                if (offsets.TryGetValue(uid, out var matching) && matching.Any(offset => Math.Abs(item.OffsetMs - offset) <= OFFSET_TOLERANCE_MS))
                {
                    names[uid] = item.UserName.Trim();
                    offsets.Remove(uid);
                    if (offsets.Count == 0)
                    {
                        return;
                    }
                }
            }
        }
    }
}
