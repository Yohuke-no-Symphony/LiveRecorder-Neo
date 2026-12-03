using System.Text;
using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAudiencePreferencesParts
{
    private const int TOPIC_SAMPLE_LIMIT = 24;

    internal static AiAudiencePreferencesInput[] Plan(AiAudiencePreferencesInput input)
    {
        var scope = input.Evidence.Where(evidence => evidence.Id == "m1").ToArray();
        var topics = input.InspectionEnabled ? [input with { Section = "Topic", Evidence = scope }] :
            input.Evidence.Where(evidence => evidence.Kind == "Danmu" ||
                input.ArchiveSources is not null && AiAudienceArchiveQuery.IsSupportedKind(evidence.Kind))
                .Chunk(TOPIC_SAMPLE_LIMIT)
                .Select(samples => input with { Section = "Topic", Evidence = [.. scope, .. samples] }).ToArray();
        if (topics.Length == 0 && input.ArchiveSources is { Count: > 0 })
        {
            topics = [input with { Section = "Topic", Evidence = scope }];
        }
        return
        [
            Section("Room", "m2", "m5", OperationsAnalyticsAiEvidenceMetrics.CROSS_ROOM_EVIDENCE_ID,
                OperationsAnalyticsAiEvidenceMetrics.GUARD_MEMBERSHIP_EVIDENCE_ID),
            Section("Time", "m3", OperationsAnalyticsAiEvidenceMetrics.TIME_ACTIVITY_EVIDENCE_ID),
            Section("Monetary", "m4", OperationsAnalyticsAiEvidenceMetrics.PAYMENT_COHORTS_EVIDENCE_ID,
                OperationsAnalyticsAiEvidenceMetrics.GUARD_MEMBERSHIP_EVIDENCE_ID),
            .. topics
        ];

        AiAudiencePreferencesInput Section(string type, params string[] ids) => input with
        {
            Section = type,
            Evidence = [.. scope, .. input.Evidence.Where(evidence => ids.Contains(evidence.Id, StringComparer.Ordinal) ||
                input.ArchiveSources is not null && type == "Monetary" && evidence.Kind == "SuperChat")]
        };
    }

    internal static AiAudiencePreferencesResult? Assemble(AiAudiencePreferencesInput input,
        IReadOnlyList<AiAudiencePreferencesResult> parts)
    {
        var overview = new StringBuilder();
        foreach (var paragraph in parts.Select(part => part.Overview.Trim()).Distinct(StringComparer.Ordinal))
        {
            var separatorLength = overview.Length == 0 ? 0 : 2;
            if (overview.Length + separatorLength + paragraph.Length > AiAudiencePreferencesValidation.MAX_OVERVIEW_LENGTH)
            {
                continue;
            }
            if (separatorLength > 0)
            {
                overview.Append("\n\n");
            }
            overview.Append(paragraph);
        }

        var findings = parts.SelectMany((part, partIndex) => part.Findings
                .Select((finding, index) => (Finding: finding, Part: partIndex, Index: index)))
            .OrderBy(item => item.Index).ThenBy(item => item.Part)
            .GroupBy(item => (item.Finding.Category, item.Finding.Summary.Trim()))
            .Take(AiAudiencePreferencesValidation.MAX_FINDINGS)
            .Select(group =>
            {
                var first = group.First();
                var ids = group.SelectMany(item => item.Finding.EvidenceIds).Distinct(StringComparer.Ordinal)
                    .Take(AiAudiencePreferencesValidation.MAX_REFERENCES).ToArray();
                return (Finding: first.Finding with { EvidenceIds = ids }, first.Part, first.Index);
            })
            .OrderBy(item => item.Part).ThenBy(item => item.Index)
            .Select(item => item.Finding).ToArray();
        var limitations = parts.SelectMany(part => part.Limitations).Select(limitation => limitation.Trim());
        if (!input.InspectionEnabled && !input.Evidence.Any(evidence => AiAudiencePreferencesValidation.IsAudienceComment(evidence.Kind)))
        {
            limitations = limitations.Prepend(input.ArchiveSources is null ? NoDanmuLimitation(input.Language) : NoAudienceComments(input.Language));
        }

        var result = new AiAudiencePreferencesResult
        {
            Overview = overview.ToString(),
            Findings = findings,
            Limitations = limitations.Distinct(StringComparer.Ordinal).Take(AiAudiencePreferencesValidation.MAX_LIMITATIONS).ToArray()
        };
        return AiAudiencePreferencesValidation.IsValid(result, input) ? result : null;
    }

    private static string NoDanmuLimitation(string language) => language switch
    {
        "en-US" => "There were no ordinary chat samples to assess topic preferences.",
        "ja-JP" => "通常のコメントのサンプルがないため、話題の傾向は判断できません。",
        _ => "缺少普通弹幕样本，无法评估话题偏好。"
    };

    private static string NoAudienceComments(string language) => language switch
    {
        "en-US" => "The evidence contains no audience messages or Super Chat text to support topic preferences.",
        "ja-JP" => "視聴者コメントやスーパーチャットの本文がなく、話題の傾向は判断できません。",
        _ => "缺少观众弹幕或 SC 正文，无法评估话题偏好。"
    };
}
