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

        if (!TryIndexEvidence(input.Evidence, out var evidence))
        {
            return false;
        }

        if (result.Limitations.Length == 0 && (result.Findings.Length == 0 || input.Section is null && !evidence.ContainsValue("Danmu")))
        {
            return false;
        }

        return result.Findings.All(finding => IsValidFinding(finding, input.Section, evidence));
    }

    /// <summary>检查运营报表支持的分片和发现类别。</summary>
    public static bool IsSection(string? section) => section is "Room" or "Time" or "Monetary" or "Topic";

    /// <summary>验证单条增量发现及其已经交付的证据。</summary>
    public static bool IsValidFinding(AiAudiencePreferenceFinding? finding, string section, IEnumerable<AiAudienceEvidence> suppliedEvidence) =>
        TryIndexEvidence(suppliedEvidence, out var evidence) && IsValidFinding(finding, section, evidence);

    private static bool TryIndexEvidence(IEnumerable<AiAudienceEvidence> items, out Dictionary<string, string> evidence)
    {
        evidence = new(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is null || !HasText(item.Id, 12) || item.Kind is not ("Metrics" or "Danmu") ||
                !evidence.TryAdd(item.Id, item.Kind))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsValidFinding(AiAudiencePreferenceFinding? finding, string? section, IReadOnlyDictionary<string, string> evidence)
    {
        if (finding is null || !IsSection(finding.Category) || section is not null && finding.Category != section ||
            !HasText(finding.Summary, MAX_FINDING_LENGTH) ||
            finding.EvidenceIds is null || finding.EvidenceIds.Length is < 1 or > MAX_REFERENCES)
        {
            return false;
        }

        var cited = new HashSet<string>(StringComparer.Ordinal);
        var citesDanmu = false;
        foreach (var id in finding.EvidenceIds)
        {
            if (id is null || !evidence.TryGetValue(id, out var kind) || !cited.Add(id))
            {
                return false;
            }
            citesDanmu |= kind == "Danmu";
        }
        return finding.Category != "Topic" || citesDanmu;
    }

    private static bool HasText(string? value, int maximumLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximumLength;
}
