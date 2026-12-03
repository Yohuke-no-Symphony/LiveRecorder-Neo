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
    private const int GROUP_SAMPLE_CHARACTER_LIMIT = 16384;
    private const int USER_SAMPLE_CHARACTER_LIMIT = 4096;
    private const int ACTIVITY_SAMPLES_PER_KIND = 3;

    internal async Task<AiAudiencePreferencesInput> BuildAsync(OperationsAnalyticsJob job, OperationsAnalyticsReport report,
        string? uid, string language, CancellationToken cancellationToken, bool inspectionEnabled = false)
    {
        var ownerId = job.OwnerId ?? throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_NOT_FOUND, 404);
        var input = await reports.ReadInputAsync(job, cancellationToken);
        var aliases = OperationsAnalyticsAiEvidenceMetrics.RoomAliases(report, language);
        var path = indexes.IndexPath(job);
        var combinations = Array.Empty<OperationsAnalyticsCombination>();
        OperationsGuardRoom[] guardRooms = [];
        OperationsAnalyticsUserDetail? user = null;
        OperationsAnalyticsEvidenceReference[] references;
        OperationsAnalyticsActivitySample[] activitySamples;
        if (uid is null)
        {
            guardRooms = await reports.ReadGuardRoomsAsync(job, report, cancellationToken);
            combinations = await OperationsAnalyticsReportArtifact.ReadAsync<OperationsAnalyticsCombination[]>(path,
                "combinations/1.json", cancellationToken) ?? [];
            references = inspectionEnabled ? [] : await OperationsAnalyticsReportArtifact.ReadAsync<OperationsAnalyticsEvidenceReference[]>(path,
                "evidence.json", cancellationToken) ?? [];
            activitySamples = report.ActivityInsights is null ? []
                : await OperationsAnalyticsReportArtifact.ReadAsync<OperationsAnalyticsActivitySample[]>(path,
                    "activity-evidence.json", cancellationToken) ?? [];
        }
        else
        {
            var artifact = await reports.ReadUserAsync(job, uid, cancellationToken)
                ?? throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_NOT_FOUND, 404);
            user = await reports.ReadGuardMembershipsAsync(job, report, artifact.Detail, cancellationToken);
            references = inspectionEnabled ? [] : artifact.Evidence;
            activitySamples = user.Activity is null ? [] : artifact.ActivitySamples;
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(report.TimeZone);
        var sources = await archiveReader.DescribeAsync(input, aliases, cancellationToken);
        var byId = sources.ToDictionary(source => source.Id, StringComparer.Ordinal);
        var bySession = input.Sources.Where(source => byId.ContainsKey(source.Id))
            .ToDictionary(source => source.SessionId, source => byId[source.Id], StringComparer.Ordinal);
        var ordinary = inspectionEnabled ? [] : references.Take(SampleLimit(input.Query.Parameters, user is not null)).ToArray();
        var activity = activitySamples.Where(sample => IsActivitySample(sample, user?.Uid))
            .GroupBy(sample => sample.Kind, StringComparer.Ordinal)
            .SelectMany(group => group.Take(ACTIVITY_SAMPLES_PER_KIND)).ToArray();
        var texts = await ReadTextsAsync(input, ordinary.Concat(activity.SelectMany(sample => new[] { sample.First, sample.Last })),
            user?.Uid, bySession, zone, cancellationToken);
        var verifiedActivity = activity.Where(sample => texts.ContainsKey(sample.First) && texts.ContainsKey(sample.Last)).ToArray();
        var evidence = OperationsAnalyticsAiEvidenceMetrics.Build(report, user, combinations, aliases, language,
            verifiedActivity, bySession, guardRooms);
        if (!inspectionEnabled)
        {
            var supplemental = await archiveReader.SampleAsync(input, sources, ownerId, user?.Uid, cancellationToken);
            var characterLimit = user is null ? GROUP_SAMPLE_CHARACTER_LIMIT : USER_SAMPLE_CHARACTER_LIMIT;
            AddDanmuEvidence(evidence, ordinary, texts, bySession, zone, characterLimit);
            foreach (var kind in supplemental.GroupBy(item => item.Kind, StringComparer.Ordinal))
            {
                var remaining = characterLimit;
                foreach (var item in kind)
                {
                    if (item.Text.Length <= remaining)
                    {
                        evidence.Add(item);
                        remaining -= item.Text.Length;
                    }
                }
            }
        }
        return new()
        {
            Scope = user is null ? "Group" : "User", Language = language, Evidence = evidence,
            UsesOriginalDanmu = true, ArchiveSources = sources, InspectionEnabled = inspectionEnabled
        };
    }

    private async Task<IReadOnlyDictionary<OperationsAnalyticsEvidenceReference, string>> ReadTextsAsync(
        OperationsAnalyticsReportInput input, IEnumerable<OperationsAnalyticsEvidenceReference> references, string? uid,
        IReadOnlyDictionary<string, AiAudienceArchiveSource> bySession, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        var versions = input.Sources.ToDictionary(source => source.SessionId, source => source.Fingerprint, StringComparer.Ordinal);
        var range = OperationsAnalyticsCalendar.RangeUtc(input);
        var candidates = references.Where(reference => reference?.Sample is not null && bySession.ContainsKey(reference.SessionId) &&
                versions[reference.SessionId] == reference.Fingerprint && (uid is null || reference.UserId == uid))
            .Distinct()
            .Select((reference, position) => (Reference: reference, Position: position))
            .ToArray();
        var texts = new Dictionary<int, string>();
        foreach (var group in candidates.GroupBy(item => item.Reference.SessionId, StringComparer.Ordinal))
        {
            var archive = await archives.FindAsync(group.Key, cancellationToken);
            if (archive is null || archive.Input.Fingerprint != versions[group.Key] || archive.Input.TimeZone != input.TimeZone)
            {
                continue;
            }
            foreach (var source in group.GroupBy(item => item.Reference.Sample.SourceId, StringComparer.Ordinal))
            {
                await OperationsAnalyticsAiDanmuReader.ReadAsync(reader, archive, range, zone, uid, source.Key,
                    source, texts, cancellationToken);
            }
        }

        return texts.ToDictionary(item => candidates[item.Key].Reference, item => item.Value);
    }

    private static void AddDanmuEvidence(List<AiAudienceEvidence> evidence, OperationsAnalyticsEvidenceReference[] references,
        IReadOnlyDictionary<OperationsAnalyticsEvidenceReference, string> texts,
        IReadOnlyDictionary<string, AiAudienceArchiveSource> bySession, TimeZoneInfo zone, int remainingCharacters)
    {
        var number = 0;
        foreach (var reference in references)
        {
            if (reference is null || !texts.TryGetValue(reference, out var text) || text.Length > remainingCharacters)
            {
                continue;
            }

            remainingCharacters -= text.Length;
            var sample = reference.Sample;
            var source = bySession[reference.SessionId];
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(sample.OccurredAtUtc, DateTimeKind.Utc), zone);
            evidence.Add(new()
            {
                Id = "d" + (++number).ToString(CultureInfo.InvariantCulture),
                Kind = "Danmu",
                Label = source.Room + " · " + local.ToString("yyyy-MM-dd HH':00'", CultureInfo.InvariantCulture),
                Text = text,
                SourceId = source.Id,
                OffsetMs = (sample.OccurredAtUtc - source.StartedAtUtc).TotalMilliseconds
            });
        }
    }

    private static int SampleLimit(OperationsAnalyticsParameters? parameters, bool personal) => personal
        ? Math.Clamp(parameters?.UserDanmuSampleLimit ?? OperationsAnalyticsParameters.MAX_USER_DANMU_SAMPLES, 0,
            OperationsAnalyticsParameters.MAX_USER_DANMU_SAMPLES)
        : Math.Clamp(parameters?.GroupDanmuSampleLimit ?? OperationsAnalyticsParameters.MAX_GROUP_DANMU_SAMPLES, 0,
            OperationsAnalyticsParameters.MAX_GROUP_DANMU_SAMPLES);

    private static bool IsActivitySample(OperationsAnalyticsActivitySample? sample, string? uid) =>
        sample is { First: { Sample: not null } first, Last: { Sample: not null } last } &&
        (sample.Kind == "Continuous" || sample.Kind == "CrossRoom" && first.RoomId != last.RoomId) &&
        !string.IsNullOrEmpty(first.UserId) && first.UserId == last.UserId && (uid is null || uid == first.UserId) &&
        first.Sample.OccurredAtUtc <= last.Sample.OccurredAtUtc;
}
