namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>标识固定事件来源及其到逻辑场次的时间投影。</summary>
public sealed record OperationsAnalyticsSource
{
    public string Id { get; init; } = "";
    public long Length { get; init; }
    public double OffsetMs { get; init; }
    public double FromMs { get; init; }
    public double? ToMs { get; init; }
    public bool IsAvailable { get; init; }
}
