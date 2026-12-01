using System.Globalization;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsAiEvidenceBuilder(EventArchiveReader reader, OperationsAnalyticsReportService reports,
    OperationsAnalyticsArchiveCatalog archives, OperationsAnalyticsIndexStore indexes, OperationsAudienceArchiveReader archiveReader)
{
    private const int GROUP_SAMPLE_LIMIT = 96;
    private const int USER_SAMPLE_LIMIT = 24;
    private const int GROUP_SAMPLE_CHARACTER_LIMIT = 16384;
    private const int USER_SAMPLE_CHARACTER_LIMIT = 4096;

    internal async Task<AiAudiencePreferencesInput> BuildAsync(OperationsAnalyticsJob job, OperationsAnalyticsReport report,
        string? uid, string language, CancellationToken cancellationToken)
    {
        var ownerId = job.OwnerId ?? throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_NOT_FOUND, 404);
        var input = await reports.ReadInputAsync(job, cancellationToken);
        var aliases = OperationsAnalyticsAiEvidenceMetrics.RoomAliases(report, language);
        var path = indexes.IndexPath(job);
        var combinations = Array.Empty<OperationsAnalyticsCombination>();
        OperationsAnalyticsUserDetail? user = null;
        OperationsAnalyticsEvidenceReference[] references;
        if (uid is null)
        {
            combinations = await OperationsAnalyticsReportArtifact.ReadAsync<OperationsAnalyticsCombination[]>(path,
                "combinations/1.json", cancellationToken) ?? [];
            references = await OperationsAnalyticsReportArtifact.ReadAsync<OperationsAnalyticsEvidenceReference[]>(path,
                "evidence.json", cancellationToken) ?? [];
        }
        else
        {
            var artifact = await reports.ReadUserAsync(job, uid, cancellationToken)
                ?? throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_NOT_FOUND, 404);
            user = artifact.Detail;
            references = artifact.Evidence;
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(report.TimeZone);
        var sources = await archiveReader.DescribeAsync(input, aliases, cancellationToken);
        var samples = await ReadSamplesAsync(input, report, references, user?.Uid, aliases, sources, zone, cancellationToken);
        var supplemental = await archiveReader.SampleAsync(input, sources, ownerId, user?.Uid, cancellationToken);
        var evidence = OperationsAnalyticsAiEvidenceMetrics.Build(report, user, combinations, aliases, language);
        evidence.AddRange(samples);
        foreach (var kind in supplemental.GroupBy(item => item.Kind, StringComparer.Ordinal))
        {
            var remaining = user is null ? GROUP_SAMPLE_CHARACTER_LIMIT : USER_SAMPLE_CHARACTER_LIMIT;
            foreach (var item in kind)
            {
                if (item.Text.Length <= remaining)
                {
                    evidence.Add(item);
                    remaining -= item.Text.Length;
                }
            }
        }
        return new()
        {
            Scope = user is null ? "Group" : "User", Language = language, Evidence = evidence,
            UsesOriginalDanmu = true, ArchiveSources = sources
        };
    }

    private async Task<AiAudienceEvidence[]> ReadSamplesAsync(OperationsAnalyticsReportInput input, OperationsAnalyticsReport report,
        OperationsAnalyticsEvidenceReference[] references, string? uid, IReadOnlyDictionary<string, string> aliases,
        IReadOnlyList<AiAudienceArchiveSource> sources, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        var versions = input.Sources.ToDictionary(source => source.SessionId, source => source.Fingerprint, StringComparer.Ordinal);
        var byId = sources.ToDictionary(source => source.Id, StringComparer.Ordinal);
        var bySession = input.Sources.Where(source => byId.ContainsKey(source.Id))
            .ToDictionary(source => source.SessionId, source => byId[source.Id], StringComparer.Ordinal);
        var candidates = references.Take(uid is null ? GROUP_SAMPLE_LIMIT : USER_SAMPLE_LIMIT)
            .Select((reference, position) => (Reference: reference, Position: position))
            .Where(item => item.Reference?.Sample is not null && aliases.ContainsKey(item.Reference.RoomId) &&
                versions.TryGetValue(item.Reference.SessionId, out var version) && version == item.Reference.Fingerprint &&
                (uid is null || item.Reference.UserId == uid)).ToArray();
        var texts = new Dictionary<int, string>();
        foreach (var group in candidates.GroupBy(item => item.Reference.SessionId, StringComparer.Ordinal))
        {
            var archive = await archives.FindAsync(group.Key, cancellationToken);
            if (archive is null || archive.Input.Fingerprint != versions[group.Key] || archive.Input.TimeZone != report.TimeZone)
            {
                continue;
            }
            foreach (var source in group.GroupBy(item => item.Reference.Sample.SourceId, StringComparer.Ordinal))
            {
                await OperationsAnalyticsAiDanmuReader.ReadAsync(reader, archive, report.Query, zone, uid, source.Key,
                    source, texts, cancellationToken);
            }
        }

        var remainingCharacters = uid is null ? GROUP_SAMPLE_CHARACTER_LIMIT : USER_SAMPLE_CHARACTER_LIMIT;
        var evidence = new List<AiAudienceEvidence>();
        foreach (var item in candidates)
        {
            if (!texts.TryGetValue(item.Position, out var text) || text.Length > remainingCharacters)
            {
                continue;
            }

            remainingCharacters -= text.Length;
            var sample = item.Reference.Sample;
            var source = bySession.GetValueOrDefault(item.Reference.SessionId);
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(sample.OccurredAtUtc, DateTimeKind.Utc), zone);
            evidence.Add(new()
            {
                Id = "d" + (evidence.Count + 1).ToString(CultureInfo.InvariantCulture),
                Kind = "Danmu",
                Label = aliases[item.Reference.RoomId] + " · " + local.ToString("yyyy-MM-dd HH':00'", CultureInfo.InvariantCulture),
                Text = text,
                SourceId = source?.Id,
                OffsetMs = source is null ? null : (sample.OccurredAtUtc - source.StartedAtUtc).TotalMilliseconds
            });
        }
        return evidence.ToArray();
    }
}
