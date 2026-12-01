using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Application.Library.LiveMarkers;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAudienceArchiveReader(EventArchiveReader reader, OperationsAnalyticsArchiveCatalog archives,
    ISessionLiveMarkerService liveMarkers, ISettingsStore settings)
{
    private const int MAXIMUM_TEXT_LENGTH = 4096;
    private const int MAXIMUM_MARKER_FILES_PER_PAGE = 16;
    private const int SAMPLE_SOURCE_LIMIT = 6;

    internal async Task<IReadOnlyList<AiAudienceArchiveSource>> DescribeAsync(OperationsAnalyticsReportInput input,
        IReadOnlyDictionary<string, string> aliases, CancellationToken cancellationToken)
    {
        var range = OperationsAnalyticsCalendar.RangeUtc(input);
        var current = (await archives.FindScopeAsync(input.Query, await settings.GetAsync(cancellationToken), cancellationToken, range))
            .ToDictionary(archive => archive.Input.SessionId, StringComparer.Ordinal);
        var sources = new List<AiAudienceArchiveSource>();
        foreach (var fixedSource in input.Sources)
        {
            if (current.TryGetValue(fixedSource.SessionId, out var archive) &&
                aliases.TryGetValue(archive.Input.RoomId.ToString(CultureInfo.InvariantCulture), out var room) &&
                DescribeSource(input, fixedSource, archive, room, range) is { } source)
            {
                sources.Add(source);
            }
        }
        return sources;
    }

    internal async Task<AiAudienceArchivePage> ReadAsync(OperationsAnalyticsReportInput input, AiAudienceArchiveSource source,
        AiAudienceArchiveQuery query, string ownerId, string? uid, string language, CancellationToken cancellationToken,
        bool restrictSubject = false)
    {
        if (query.SourceId != source.Id || !AiAudienceArchiveQuery.IsSupportedKind(query.Kind) || query.Cursor is < 0 ||
            query.Limit is < 1 or > AiAudienceArchiveQuery.MAXIMUM_PAGE_SIZE ||
            query.Search is { Length: > AiAudienceArchiveQuery.MAXIMUM_SEARCH_LENGTH } ||
            !double.IsFinite(query.FromMs) || !double.IsFinite(query.ToMs) || query.FromMs < source.FromMs ||
            query.ToMs > source.ToMs || query.ToMs <= query.FromMs || query.ToMs - query.FromMs > AiAudienceArchiveQuery.MAXIMUM_WINDOW_MS ||
            restrictSubject && uid is not null && query.Kind == "LiveMarker")
        {
            return Error(MessageCode.REQUEST_INVALID);
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(input.TimeZone);
        var range = OperationsAnalyticsCalendar.RangeUtc(input);
        var archive = await FindAsync(input, source, range, cancellationToken);
        if (archive is null)
        {
            return Error(MessageCode.AI_SOURCE_UNAVAILABLE);
        }
        var page = await ReadVerifiedAsync(archive, source, query, ownerId, uid, zone, cancellationToken, restrictSubject);
        return page.Error is null && await FindAsync(input, source, range, cancellationToken) is null
            ? Error(MessageCode.AI_SOURCE_UNAVAILABLE) : page;
    }

    internal async Task<bool> IsRevisionCurrentAsync(OperationsAnalyticsReportInput input, AiAudienceArchiveSource source,
        string ownerId, string kind, string? revision, CancellationToken cancellationToken)
    {
        var archive = await FindAsync(input, source, OperationsAnalyticsCalendar.RangeUtc(input), cancellationToken);
        if (archive is null)
        {
            return false;
        }
        if (kind == "LiveMarker")
        {
            var files = await liveMarkers.ListAsync(archive.Input.SessionId, new LiveMarkerActor(ownerId, "", false), cancellationToken);
            return MarkerRevision(archive.Input.Fingerprint, files.Files) == revision;
        }
        return archive.Input.Fingerprint == revision;
    }

    internal async Task<IReadOnlyList<AiAudienceEvidence>> SampleAsync(OperationsAnalyticsReportInput input,
        IReadOnlyList<AiAudienceArchiveSource> sources, string ownerId, string? uid, CancellationToken cancellationToken)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(input.TimeZone);
        var range = OperationsAnalyticsCalendar.RangeUtc(input);
        var byRoom = sources.OrderBy(source => source.StartedAtUtc).ToLookup(source => source.Room, StringComparer.Ordinal);
        var roomGroups = byRoom.Select(group => group.ToArray()).ToArray();
        var selected = roomGroups.SelectMany(group => group.Select((source, index) => (Source: source, Index: index)))
            .OrderBy(item => item.Index).Take(SAMPLE_SOURCE_LIMIT).Select(item => item.Source);
        var samples = new List<AiAudienceEvidence>();
        foreach (var source in selected)
        {
            var archive = await FindAsync(input, source, range, cancellationToken);
            if (archive is null)
            {
                continue;
            }
            foreach (var kind in new[] { "Translation", "SuperChat", "LiveMarker" })
            {
                var page = await ReadVerifiedAsync(archive, source, new()
                {
                    SourceId = source.Id, Kind = kind, FromMs = source.FromMs, ToMs = source.ToMs, Limit = 1
                }, ownerId, uid, zone, cancellationToken);
                samples.AddRange(page.Items);
            }
        }
        return samples;
    }

    internal async Task<OperationsAnalyticsArchive?> FindAsync(OperationsAnalyticsReportInput input, AiAudienceArchiveSource source,
        (DateTime FromUtc, DateTime ToUtc) range, CancellationToken cancellationToken)
    {
        var fixedSource = input.Sources.FirstOrDefault(candidate => candidate.Id == source.Id);
        if (fixedSource is null)
        {
            return null;
        }
        var archive = await archives.FindAsync(fixedSource.SessionId, cancellationToken);
        return archive is not null && DescribeSource(input, fixedSource, archive, source.Room, range) == source ? archive : null;
    }

    internal static AiAudienceArchiveSource? DescribeSource(OperationsAnalyticsReportInput input, OperationsAnalyticsReportSource fixedSource,
        OperationsAnalyticsArchive archive, string room, (DateTime FromUtc, DateTime ToUtc) range)
    {
        if (!int.TryParse(fixedSource.Id, NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
            string.IsNullOrWhiteSpace(room) || fixedSource.Fingerprint != archive.Input.Fingerprint ||
            archive.Input.TimeZone != input.TimeZone || !input.Query.RoomIds.Contains(archive.Input.RoomId.ToString(CultureInfo.InvariantCulture)))
        {
            return null;
        }
        var started = archive.Input.StartedAtUtc;
        var fromMs = Math.Max(0, (range.FromUtc - started).TotalMilliseconds);
        var toMs = Math.Min(archive.Input.DurationMs, (range.ToUtc - started).TotalMilliseconds);
        return fromMs < toMs ? new() { Id = fixedSource.Id, Room = room, StartedAtUtc = started, FromMs = fromMs, ToMs = toMs } : null;
    }

    private async Task<AiAudienceArchivePage> ReadVerifiedAsync(OperationsAnalyticsArchive archive, AiAudienceArchiveSource source,
        AiAudienceArchiveQuery query, string ownerId, string? uid, TimeZoneInfo zone, CancellationToken cancellationToken,
        bool restrictSubject = false)
    {
        try
        {
            return query.Kind == "LiveMarker"
                ? await ReadMarkersAsync(archive.Input, source, query, ownerId, zone, cancellationToken)
                : await ReadEventsAsync(archive, source, query, uid, zone, cancellationToken, restrictSubject);
        }
        catch (RegexMatchTimeoutException)
        {
            return Error(MessageCode.TRANSLATION_DANMU_PATTERN_TIMEOUT);
        }
        catch (InfrastructureException error) when (error.Code == nameof(MessageCode.TRANSLATION_DANMU_PATTERN_INVALID))
        {
            return Error(MessageCode.TRANSLATION_DANMU_PATTERN_INVALID);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InfrastructureException or JsonException)
        {
            return Error(MessageCode.AI_SOURCE_UNAVAILABLE);
        }
    }

    private async Task<AiAudienceArchivePage> ReadEventsAsync(OperationsAnalyticsArchive archive, AiAudienceArchiveSource source,
        AiAudienceArchiveQuery query, string? uid, TimeZoneInfo zone, CancellationToken cancellationToken, bool restrictSubject)
    {
        var recordedKind = query.Kind == "SuperChat" ? "SuperChat" : "Danmu";
        var translations = recordedKind == "Danmu" ? TranslationDanmuPattern.Create(archive.Input.TranslationPattern) : null;
        var subject = query.Kind == "Translation" && !restrictSubject ? null : uid;
        var page = new OperationsAudienceArchivePageBuilder(query, archive.Input.Fingerprint);
        foreach (var slice in archive.Input.Sources.Where(slice => slice.IsAvailable))
        {
            var from = Math.Max(slice.FromMs, query.FromMs - slice.OffsetMs);
            var to = Math.Min(slice.ToMs ?? double.MaxValue, query.ToMs - slice.OffsetMs);
            if (to <= from)
            {
                continue;
            }
            if (!archive.SourcePaths.TryGetValue(slice.Id, out var path))
            {
                return Error(MessageCode.AI_SOURCE_UNAVAILABLE);
            }
            await using var snapshot = await reader.OpenSnapshotAsync(Path.GetDirectoryName(path)!, cancellationToken);
            if (snapshot is null || snapshot.Stream.Length != slice.Length)
            {
                return Error(MessageCode.AI_SOURCE_UNAVAILABLE);
            }
            foreach (var block in snapshot.Blocks)
            {
                if (block.MaxMs < from || block.MinMs >= to || !block.Kinds.Contains(recordedKind) || page.Skip(block.Count))
                {
                    continue;
                }
                await foreach (var item in EventArchiveReader.ReadBlockAsync(snapshot, block, cancellationToken))
                {
                    if (page.Advance() && page.Collect(EventEvidence(archive.Input, source, query, zone, slice, item,
                            from, to, recordedKind, subject, translations)) is { } result)
                    {
                        return result;
                    }
                }
            }
        }
        return page.Complete();
    }

    private static AiAudienceEvidence? EventEvidence(OperationsAnalyticsInput archive, AiAudienceArchiveSource source,
        AiAudienceArchiveQuery query, TimeZoneInfo zone, OperationsAnalyticsSource slice, RecordedEventEnvelope item,
        double from, double to, string recordedKind, string? uid, Regex? translations)
    {
        if (item.Kind != recordedKind || item.Sequence < 1 || !double.IsFinite(item.OffsetMs) || item.OffsetMs < from || item.OffsetMs >= to ||
            uid is not null && NormalizeUid(item.UserId) != uid || !MatchesText(item.Text, query.Search) ||
            translations is not null && translations.IsMatch(item.Text) != (query.Kind == "Translation"))
        {
            return null;
        }
        var id = EvidenceId(new { archive.SessionId, archive.Fingerprint, SourceId = slice.Id, item.Sequence });
        return Evidence(source, zone, id, query.Kind, item.OffsetMs + slice.OffsetMs, item.Text,
            recordedKind == "SuperChat" && item.Amount is >= 0 && item.PriceSource != "Unknown" ? item.Amount : null);
    }

    private async Task<AiAudienceArchivePage> ReadMarkersAsync(OperationsAnalyticsInput archive, AiAudienceArchiveSource source,
        AiAudienceArchiveQuery query, string ownerId, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        var actor = new LiveMarkerActor(ownerId, "", false);
        var files = await liveMarkers.ListAsync(archive.SessionId, actor, cancellationToken);
        var revision = MarkerRevision(archive.Fingerprint, files.Files);
        var page = new OperationsAudienceArchivePageBuilder(query, revision);
        var opened = 0;
        AiAudienceArchivePage? result = null;
        foreach (var file in files.Files.OrderBy(file => file.Id, StringComparer.Ordinal))
        {
            if (file.EntryCount == 0 || page.Skip(file.EntryCount))
            {
                continue;
            }
            if (opened >= MAXIMUM_MARKER_FILES_PER_PAGE && page.Continue() is { } continued)
            {
                result = continued;
                break;
            }
            opened++;
            var record = await liveMarkers.GetAsync(archive.SessionId, file.Id, actor, cancellationToken);
            if (record.File.Revision != file.Revision)
            {
                return Error(MessageCode.AI_SOURCE_UNAVAILABLE);
            }
            foreach (var entry in record.Entries)
            {
                if (!page.Advance())
                {
                    continue;
                }
                AiAudienceEvidence? evidence = null;
                if (double.IsFinite(entry.OffsetMs) && entry.OffsetMs >= query.FromMs && entry.OffsetMs < query.ToMs &&
                    MatchesText(entry.Message, query.Search))
                {
                    var id = EvidenceId(new { archive.SessionId, File = file.Id, file.Revision, entry.Index });
                    evidence = Evidence(source, zone, id, query.Kind, entry.OffsetMs, entry.Message);
                }
                if (page.Collect(evidence) is { } completed)
                {
                    result = completed;
                    break;
                }
            }
            if (result is not null)
            {
                break;
            }
        }
        var after = await liveMarkers.ListAsync(archive.SessionId, actor, cancellationToken);
        return MarkerRevision(archive.Fingerprint, after.Files) == revision ? result ?? page.Complete() :
            Error(MessageCode.AI_SOURCE_UNAVAILABLE);
    }

    private static AiAudienceEvidence Evidence(AiAudienceArchiveSource source, TimeZoneInfo zone, string id, string kind,
        double offset, string text, decimal? amount = null)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(source.StartedAtUtc.AddMilliseconds(offset), zone);
        return new()
        {
            Id = id, Kind = kind, Label = source.Room + " · " + local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Text = text, SourceId = source.Id, OffsetMs = offset, Amount = amount
        };
    }

    private static bool MatchesText(string text, string? search) => !string.IsNullOrWhiteSpace(text) &&
        text.Length <= MAXIMUM_TEXT_LENGTH && (string.IsNullOrEmpty(search) || text.Contains(search, StringComparison.OrdinalIgnoreCase));

    private static string? NormalizeUid(string? value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number.ToString(CultureInfo.InvariantCulture) : null;

    private static string EvidenceId<T>(T identity) => "a" + Hash(identity)[..24];

    private static string MarkerRevision(string fingerprint, IReadOnlyList<LiveMarkerFileSummary> files) =>
        Hash(new { fingerprint, Files = files.OrderBy(file => file.Id, StringComparer.Ordinal).Select(file => new { file.Id, file.Revision }) });

    private static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static AiAudienceArchivePage Error(MessageCode code) => new() { Error = code.ToString() };
}
