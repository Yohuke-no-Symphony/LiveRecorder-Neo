namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>在执行节点与主站复核偏好报告的结构及证据范围。</summary>
public static class AiAudiencePreferencesValidation
{
    public const int MAX_OVERVIEW_LENGTH = 2000;
    public const int MAX_LIMITATIONS = 8;
    public const int MAX_LIMITATION_LENGTH = 400;
    public const int MAX_FINDINGS = 16;
    public const int MAX_FINDING_LENGTH = 800;
    public const int MAX_REFERENCES = 8;
    public const int LEGACY_EVIDENCE_ID_LENGTH = 12;
    public const int MAX_EVIDENCE_ID_LENGTH = 32;

    /// <summary>验证字段、引用和弹幕不足时的适用范围说明。</summary>
    public static bool IsValid(AiAudiencePreferencesResult? result, AiAudiencePreferencesInput input)
    {
        if (result is null || input.Section is { } section && !IsSection(section) || !HasText(result.Overview, MAX_OVERVIEW_LENGTH) ||
            result.Limitations is null || result.Limitations.Length > MAX_LIMITATIONS ||
            result.Limitations.Any(item => !HasText(item, MAX_LIMITATION_LENGTH)) ||
            result.Findings is null || result.Findings.Length > MAX_FINDINGS)
        {
            return false;
        }

        var usesArchiveEvidence = input.ArchiveSources is not null;
        if (!TryIndexEvidence(input.Evidence, usesArchiveEvidence, out var evidence))
        {
            return false;
        }

        if (result.Limitations.Length == 0 && (result.Findings.Length == 0 ||
            input.Section is null && !evidence.Values.Any(IsAudienceComment)))
        {
            return false;
        }

        return result.Findings.All(finding => IsValidFinding(finding, input.Section, evidence, usesArchiveEvidence));
    }

    /// <summary>检查运营报表支持的分片和发现类别。</summary>
    public static bool IsSection(string? section) => section is "Room" or "Time" or "Monetary" or "Topic";

    /// <summary>判断资料能否直接支持一条观众话题发现。</summary>
    public static bool IsAudienceComment(string kind) => kind is "Danmu" or "SuperChat";

    /// <summary>验证单条增量发现及其已经交付的证据。</summary>
    public static bool IsValidFinding(AiAudiencePreferenceFinding? finding, string section, IEnumerable<AiAudienceEvidence> suppliedEvidence,
        bool usesArchiveEvidence = false) =>
        TryIndexEvidence(suppliedEvidence, usesArchiveEvidence, out var evidence) &&
        IsValidFinding(finding, section, evidence, usesArchiveEvidence);

    private static bool TryIndexEvidence(IEnumerable<AiAudienceEvidence> items, bool usesArchiveEvidence, out Dictionary<string, string> evidence)
    {
        evidence = new(StringComparer.Ordinal);
        var maxIdLength = usesArchiveEvidence ? MAX_EVIDENCE_ID_LENGTH : LEGACY_EVIDENCE_ID_LENGTH;
        foreach (var item in items)
        {
            if (item is null || !HasText(item.Id, maxIdLength) ||
                (item.Kind is not ("Metrics" or "Danmu") && (!usesArchiveEvidence || !AiAudienceArchiveQuery.IsSupportedKind(item.Kind))) ||
                !evidence.TryAdd(item.Id, item.Kind))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsValidFinding(AiAudiencePreferenceFinding? finding, string? section, IReadOnlyDictionary<string, string> evidence,
        bool usesArchiveEvidence)
    {
        if (finding is null || !IsSection(finding.Category) || section is not null && finding.Category != section ||
            !HasText(finding.Summary, MAX_FINDING_LENGTH) ||
            finding.EvidenceIds is null || finding.EvidenceIds.Length is < 1 or > MAX_REFERENCES)
        {
            return false;
        }

        var cited = new HashSet<string>(StringComparer.Ordinal);
        var hasDirectEvidence = !usesArchiveEvidence && finding.Category != "Topic";
        foreach (var id in finding.EvidenceIds)
        {
            if (id is null || !evidence.TryGetValue(id, out var kind) || !cited.Add(id))
            {
                return false;
            }
            hasDirectEvidence |= finding.Category switch
            {
                "Topic" => IsAudienceComment(kind),
                "Monetary" => kind is "Metrics" or "SuperChat",
                _ => kind == "Metrics" || IsAudienceComment(kind)
            };
        }
        return hasDirectEvidence;
    }

    private static bool HasText(string? value, int maximumLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximumLength;
}
