using System.Globalization;
using System.Text.RegularExpressions;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAnalyticsAiDanmuReader
{
    private const int MAXIMUM_SAMPLE_LENGTH = 4096;

    internal static async Task ReadAsync(EventArchiveReader reader, OperationsAnalyticsArchive archive,
        OperationsAnalyticsQuery query, TimeZoneInfo zone, string? uid, string sourceId,
        IEnumerable<(OperationsAnalyticsEvidenceReference Reference, int Position)> candidates,
        IDictionary<int, string> samples, CancellationToken cancellationToken)
    {
        var source = archive.Input.Sources.FirstOrDefault(item => item.Id == sourceId && item.IsAvailable);
        if (source is null || !archive.SourcePaths.TryGetValue(sourceId, out var path))
        {
            return;
        }

        await using var snapshot = await reader.OpenSnapshotAsync(Path.GetDirectoryName(path)!, cancellationToken);
        if (snapshot is null || snapshot.Stream.Length != source.Length)
        {
            return;
        }

        var translations = TranslationDanmuPattern.Create(archive.Input.TranslationPattern);
        foreach (var (reference, position) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!MatchesReference(archive, source, reference, query, zone, uid))
            {
                continue;
            }

            var text = await ReadTextAsync(snapshot, reference, translations, cancellationToken);
            if (text.Length > 0)
            {
                samples.Add(position, text);
            }
        }
    }

    private static bool MatchesReference(OperationsAnalyticsArchive archive, OperationsAnalyticsSource source,
        OperationsAnalyticsEvidenceReference reference, OperationsAnalyticsQuery query, TimeZoneInfo zone, string? uid)
    {
        var input = archive.Input;
        var location = reference.Sample;
        if (reference.SessionId != input.SessionId || reference.Fingerprint != input.Fingerprint ||
            reference.RoomId != input.RoomId.ToString(CultureInfo.InvariantCulture) || location is null ||
            location.SourceId != source.Id || location.Sequence < 1 || uid is not null && reference.UserId != uid ||
            !double.IsFinite(location.SourceOffsetMs) || location.SourceOffsetMs < 0 || location.SourceOffsetMs < source.FromMs ||
            source.ToMs is { } sourceEnd && location.SourceOffsetMs >= sourceEnd)
        {
            return false;
        }

        var offset = source.OffsetMs + location.SourceOffsetMs;
        if (!double.IsFinite(offset) || offset < 0 || offset >= input.DurationMs)
        {
            return false;
        }

        var occurred = DateTime.SpecifyKind(input.StartedAtUtc, DateTimeKind.Utc).AddMilliseconds(offset);
        var localTime = TimeZoneInfo.ConvertTimeFromUtc(occurred, zone);
        var date = DateOnly.FromDateTime(localTime);
        return date >= query.StartDate && date <= query.EndDate &&
            occurred == location.OccurredAtUtc && localTime.Hour == location.LocalHour;
    }

    private static async Task<string> ReadTextAsync(EventArchiveSnapshot snapshot, OperationsAnalyticsEvidenceReference reference,
        Regex translations, CancellationToken cancellationToken)
    {
        var location = reference.Sample;
        var block = snapshot.Blocks.FirstOrDefault(item => item.LastSequence >= location.Sequence);
        if (block is null || block.MinMs > location.SourceOffsetMs || block.MaxMs < location.SourceOffsetMs)
        {
            return "";
        }

        await foreach (var item in EventArchiveReader.ReadBlockAsync(snapshot, block, cancellationToken))
        {
            if (item.Sequence != location.Sequence)
            {
                continue;
            }
            if (item.OffsetMs != location.SourceOffsetMs || item.Kind != "Danmu" || string.IsNullOrWhiteSpace(item.Text) ||
                item.Text.Length > MAXIMUM_SAMPLE_LENGTH || NormalizeUid(item.UserId) != reference.UserId)
            {
                return "";
            }

            try
            {
                return translations.IsMatch(item.Text) ? "" : item.Text;
            }
            catch (RegexMatchTimeoutException)
            {
                return "";
            }
        }
        return "";
    }

    private static string? NormalizeUid(string? value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number.ToString(CultureInfo.InvariantCulture) : null;
}
