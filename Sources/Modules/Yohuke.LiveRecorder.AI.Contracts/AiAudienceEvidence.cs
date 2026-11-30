namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>可在偏好报告中引用的统计或普通弹幕样本。</summary>
public sealed record AiAudienceEvidence
{
    public string Id { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Label { get; init; } = "";
    public string Text { get; init; } = "";
}
