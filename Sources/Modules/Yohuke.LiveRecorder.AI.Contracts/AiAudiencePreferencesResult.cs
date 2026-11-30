namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>按固定证据生成的受众偏好报告及适用范围。</summary>
public sealed record AiAudiencePreferencesResult
{
    public string Overview { get; init; } = "";
    public string[] Limitations { get; init; } = [];
    public AiAudiencePreferenceFinding[] Findings { get; init; } = [];
}
