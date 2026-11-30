namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>一条有具体统计或弹幕样本支持的偏好观察。</summary>
public sealed record AiAudiencePreferenceFinding
{
    public string Category { get; init; } = "";
    public string Summary { get; init; } = "";
    public string[] EvidenceIds { get; init; } = [];
}
