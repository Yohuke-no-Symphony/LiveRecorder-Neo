using System.Globalization;
using Microsoft.Extensions.Caching.Memory;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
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
        if (pending.Count == 0 || input.Sources.Length == 0)
        {
            return names;
        }

        var settings = await settingsStore.GetAsync(cancellationToken);
        if (settings.TimeZone == input.TimeZone)
        {
            await ReadMissingAsync(input, settings, pending, names, cancellationToken);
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

    private async Task ReadMissingAsync(OperationsAnalyticsReportInput input, ServerSettings settings,
        IReadOnlyCollection<OperationsAnalyticsUserArtifact> pending, Dictionary<string, string> names, CancellationToken cancellationToken)
    {
        var range = OperationsAnalyticsCalendar.RangeUtc(input);
        var versions = input.Sources.ToDictionary(source => source.SessionId, source => source.Fingerprint, StringComparer.Ordinal);
        var rooms = pending.SelectMany(user => user.Detail.Rooms.Select(room => (User: user, Room: room)))
            .ToLookup(value => value.Room.RoomId, StringComparer.Ordinal);
        var scope = await archives.FindScopeAsync(input.Query, settings, cancellationToken, range);
        var candidates = scope.Where(archive => versions.GetValueOrDefault(archive.Input.SessionId) == archive.Input.Fingerprint)
            .OrderByDescending(archive => archive.Input.StartedAtUtc).ToArray();

        var expectedCount = names.Count + pending.Count;
        // Try the saved event positions first, then fill gaps from other events in the same report scope.
        foreach (var useHints in new[] { true, false })
        {
            foreach (var archive in candidates)
            {
                if (names.Count == expectedCount)
                {
                    return;
                }
                cancellationToken.ThrowIfCancellationRequested();
                var sourceInput = archive.Input;
                var roomId = sourceInput.RoomId.ToString(CultureInfo.InvariantCulture);
                if (!rooms.Contains(roomId))
                {
                    continue;
                }
                var start = DateTime.SpecifyKind(sourceInput.StartedAtUtc, DateTimeKind.Utc);
                var fromMs = Math.Max(0, (range.FromUtc - start).TotalMilliseconds);
                var toMs = Math.Min(sourceInput.DurationMs, (range.ToUtc - start).TotalMilliseconds);
                foreach (var source in sourceInput.Sources)
                {
                    var from = Math.Max(source.FromMs, Math.Max(0, fromMs - source.OffsetMs));
                    var to = Math.Min(source.ToMs ?? double.MaxValue, toMs - source.OffsetMs);
                    if (from >= to || !archive.SourcePaths.TryGetValue(source.Id, out var path))
                    {
                        continue;
                    }
                    var requested = new Dictionary<long, double[]>();
                    foreach (var (user, room) in rooms[roomId])
                    {
                        if (names.ContainsKey(user.Detail.Uid) ||
                            !long.TryParse(user.Detail.Uid, NumberStyles.None, CultureInfo.InvariantCulture, out var uid))
                        {
                            continue;
                        }
                        var hints = useHints ? Offsets(sourceInput, source, user, room, (from, to)) : [];
                        if (!useHints || hints.Length > 0)
                        {
                            requested[uid] = hints;
                        }
                    }
                    if (requested.Count > 0)
                    {
                        await ReadSourceAsync(path, source.Length, (from, to), requested, names, cancellationToken);
                    }
                }
            }
        }
    }

    private static double[] Offsets(OperationsAnalyticsInput input, OperationsAnalyticsSource source,
        OperationsAnalyticsUserArtifact user, OperationsAnalyticsUserRoom room, (double From, double To) range)
    {
        var start = DateTime.SpecifyKind(input.StartedAtUtc, DateTimeKind.Utc);
        var samples = user.Evidence.Where(reference => reference.SessionId == input.SessionId && reference.Fingerprint == input.Fingerprint &&
                reference.RoomId == room.RoomId && reference.UserId == user.Detail.Uid && reference.Sample?.SourceId == source.Id)
            .Select(reference => (DateTime?)reference.Sample.OccurredAtUtc);
        return samples.Prepend(room.FirstInteractionAtUtc).Prepend(room.FirstRevenueAtUtc).OfType<DateTime>()
            .Select(time => (time - start).TotalMilliseconds - source.OffsetMs)
            .Where(offset => offset >= range.From - OFFSET_TOLERANCE_MS && offset < range.To + OFFSET_TOLERANCE_MS).Distinct().ToArray();
    }

    private async Task ReadSourceAsync(string path, long length, (double From, double To) range, Dictionary<long, double[]> requested,
        Dictionary<string, string> names, CancellationToken cancellationToken)
    {
        await using var snapshot = await events.OpenSnapshotAsync(Path.GetDirectoryName(path)!, cancellationToken);
        if (snapshot is null || snapshot.Stream.Length != length)
        {
            return;
        }
        var times = requested.Values.SelectMany(value => value).Order().ToArray();
        foreach (var block in snapshot.Blocks.Reverse())
        {
            if (block.MaxMs < range.From || block.MinMs >= range.To || !block.Kinds.Any(AnalyticsAudienceIdentity.IsInteraction))
            {
                continue;
            }
            if (times.Length > 0)
            {
                var index = Array.BinarySearch(times, block.MinMs - OFFSET_TOLERANCE_MS);
                index = index < 0 ? ~index : index;
                if (index == times.Length || times[index] > block.MaxMs + OFFSET_TOLERANCE_MS)
                {
                    continue;
                }
            }
            await foreach (var item in EventArchiveReader.ReadBlockAsync(snapshot, block, cancellationToken))
            {
                if (item.OffsetMs < range.From || item.OffsetMs >= range.To ||
                    !AnalyticsAudienceIdentity.IsInteraction(item.Kind) || AnalyticsAudienceIdentity.NameOrNull(item.UserName) is not { } name ||
                    !long.TryParse(item.UserId, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) ||
                    !requested.TryGetValue(uid, out var hints) ||
                    hints.Length > 0 && !hints.Any(offset => Math.Abs(item.OffsetMs - offset) <= OFFSET_TOLERANCE_MS))
                {
                    continue;
                }
                names[uid.ToString(CultureInfo.InvariantCulture)] = name;
                requested.Remove(uid);
                if (requested.Count == 0)
                {
                    return;
                }
            }
        }
    }
}
