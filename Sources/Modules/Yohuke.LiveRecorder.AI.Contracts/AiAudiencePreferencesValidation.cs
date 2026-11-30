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
        if (result is null || !HasText(result.Overview, MAX_OVERVIEW_LENGTH) ||
            result.Limitations is null || result.Limitations.Length > MAX_LIMITATIONS ||
            result.Limitations.Any(item => !HasText(item, MAX_LIMITATION_LENGTH)) ||
            result.Findings is null || result.Findings.Length > MAX_FINDINGS)
        {
            return false;
        }

        var evidence = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in input.Evidence)
        {
            if (item is null || !HasText(item.Id, 12) || item.Kind is not ("Metrics" or "Danmu") ||
                !evidence.TryAdd(item.Id, item.Kind))
            {
                return false;
            }
        }

        if (result.Limitations.Length == 0 && (result.Findings.Length == 0 || !evidence.ContainsValue("Danmu")))
        {
            return false;
        }

        return result.Findings.All(finding => IsValidFinding(finding, evidence));
    }

    private static bool IsValidFinding(AiAudiencePreferenceFinding? finding, IReadOnlyDictionary<string, string> evidence)
    {
        if (finding is null || finding.Category is not ("Room" or "Time" or "Monetary" or "Topic") ||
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
