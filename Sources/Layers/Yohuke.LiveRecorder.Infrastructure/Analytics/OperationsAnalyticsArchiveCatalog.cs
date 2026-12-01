using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Library;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsArchiveCatalog(
    IMongoContext context,
    IAppPaths paths,
    ISettingsStore settingsStore,
    TimeProvider timeProvider)
{
    internal async Task<OperationsAnalyticsArchive?> FindAsync(string sessionId, CancellationToken cancellationToken)
    {
        var session = await context.Collection<BroadcastSession>("sessions")
            .Find(value => value.Id == sessionId && value.ProjectionReady && !value.IsHidden && !value.IsTrashed && value.EndedAtUtc != null)
            .FirstOrDefaultAsync(cancellationToken);
        if (session?.EndedAtUtc is null)
        {
            return null;
        }

        var settings = await settingsStore.GetAsync(cancellationToken);
        var segments = await context.Collection<RecordingSegment>("segments")
            .Find(value => value.SessionId == session.Id && value.Revision == session.MediaRevision)
            .ToListAsync(cancellationToken);
        return Create(session, segments, settings);
    }

    internal async Task<IReadOnlyList<OperationsAnalyticsArchive>> FindScopeAsync(OperationsAnalyticsQuery query,
        ServerSettings settings, CancellationToken cancellationToken)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone);
        var from = StartOfDateUtc(query.StartDate, zone);
        var to = StartOfDateUtc(query.EndDate.AddDays(1), zone);
        var roomIds = query.RoomIds.Select(id => long.Parse(id, CultureInfo.InvariantCulture)).ToArray();
        var sessions = await context.Collection<BroadcastSession>("sessions")
            .Find(value => roomIds.Contains(value.RoomId) && value.ProjectionReady && !value.IsHidden && !value.IsTrashed &&
                value.EndedAtUtc != null && value.EndedAtUtc > from && value.StartedAtUtc < to)
            .SortBy(value => value.Id).ToListAsync(cancellationToken);
        var results = new List<OperationsAnalyticsArchive>(sessions.Count);
        foreach (var batch in sessions.Chunk(128))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ids = batch.Select(session => session.Id).ToArray();
            var segments = await context.Collection<RecordingSegment>("segments")
                .Find(value => ids.Contains(value.SessionId)).ToListAsync(cancellationToken);
            var byRevision = segments.ToLookup(value => (value.SessionId, value.Revision));
            foreach (var session in batch)
            {
                results.Add(Create(session, byRevision[(session.Id, session.MediaRevision)], settings));
            }
        }
        return results;
    }

    private OperationsAnalyticsArchive Create(BroadcastSession session, IEnumerable<RecordingSegment> segments, ServerSettings settings)
    {
        var detail = SessionTimeline.Build(session, segments, timeProvider.GetUtcNow().UtcDateTime);
        var duration = Math.Max(0, Math.Min(detail.DurationMs, (session.EndedAtUtc!.Value - session.StartedAtUtc).TotalMilliseconds));
        var pattern = TranslationDanmuPattern.Resolve(session, settings);
        var pathsById = new Dictionary<string, string>(StringComparer.Ordinal);
        var sourceVersions = new List<(OperationsAnalyticsSource Source, string RelativePath, long LastWriteUtcTicks)>();
        foreach (var source in SessionGroupingService.Sources(session, duration))
        {
            if (source.ToMs is { } to && to <= source.FromMs)
            {
                continue;
            }
            var relativePath = Path.Combine(source.DirectoryPath, "弹幕", "事件.jsonl");
            var path = MediaPaths.Resolve(paths.RecordsDirectory, relativePath);
            var file = new FileInfo(path);
            var id = sourceVersions.Count.ToString(CultureInfo.InvariantCulture);
            var inputSource = new OperationsAnalyticsSource
            {
                Id = id,
                Length = file.Exists ? file.Length : 0,
                OffsetMs = source.StartOffsetMs,
                FromMs = source.FromMs,
                ToMs = source.ToMs,
                IsAvailable = file.Exists
            };
            sourceVersions.Add((inputSource, relativePath, file.Exists ? file.LastWriteTimeUtc.Ticks : 0));
            if (inputSource.IsAvailable)
            {
                pathsById.Add(id, path);
            }
        }

        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            SchemaVersion = OperationsAnalyticsIndex.CURRENT_SCHEMA_VERSION,
            session.Id,
            session.RoomId,
            session.StreamerId,
            session.StartedAtUtc,
            session.EndedAtUtc,
            session.MediaRevision,
            DurationMs = duration,
            settings.TimeZone,
            TranslationPattern = pattern,
            Sources = sourceVersions.Select(value => new { value.Source, value.RelativePath, value.LastWriteUtcTicks })
        }, JsonFiles.Options)));
        return new(new OperationsAnalyticsInput
        {
            SessionId = session.Id,
            RoomId = session.RoomId,
            StreamerId = session.StreamerId,
            StartedAtUtc = session.StartedAtUtc,
            DurationMs = duration,
            TimeZone = settings.TimeZone,
            TranslationPattern = pattern,
            Fingerprint = fingerprint,
            Sources = sourceVersions.Select(value => value.Source).ToArray()
        }, pathsById, session.Title);
    }

    internal static DateTime StartOfDateUtc(DateOnly date, TimeZoneInfo zone)
    {
        var midnight = date.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(midnight))
        {
            midnight = midnight.AddMinutes(1);
        }
        if (zone.IsAmbiguousTime(midnight))
        {
            var earliest = zone.GetAmbiguousTimeOffsets(midnight).Max();
            return new DateTimeOffset(midnight, earliest).UtcDateTime;
        }
        return TimeZoneInfo.ConvertTimeToUtc(midnight, zone);
    }
}
