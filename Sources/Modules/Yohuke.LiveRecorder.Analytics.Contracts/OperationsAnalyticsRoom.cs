namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>报表范围内直播间和用于汇总的主播身份。</summary>
public sealed record OperationsAnalyticsRoom
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string StreamerId { get; init; } = "";
    public string? AvatarUrl { get; init; }
}
