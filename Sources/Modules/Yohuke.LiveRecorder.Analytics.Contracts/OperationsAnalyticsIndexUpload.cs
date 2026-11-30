using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>提交当前归档索引成品的输入身份和校验值。</summary>
public sealed record OperationsAnalyticsIndexUpload
{
    public string Fingerprint { get; init; } = "";
    public long Length { get; init; }
    public string Sha256 { get; init; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<OperationsAnalyticsStage>? Stages { get; init; }
}
