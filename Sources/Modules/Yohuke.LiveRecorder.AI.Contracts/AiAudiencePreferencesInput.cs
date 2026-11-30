namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>固定到一份运营报表的群体或单用户证据。</summary>
public sealed record AiAudiencePreferencesInput
{
    public string Scope { get; init; } = "Group";
    public string Language { get; init; } = "zh-CN";
    public IReadOnlyList<AiAudienceEvidence> Evidence { get; init; } = [];

    /// <summary>新任务使用弹幕原文及对应的提示词，历史任务沿用其原有请求指纹。</summary>
    public bool UsesOriginalDanmu { get; init; }
}
