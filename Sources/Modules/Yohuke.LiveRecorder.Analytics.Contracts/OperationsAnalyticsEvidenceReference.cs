namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>绑定到归档版本的普通弹幕证据定位。</summary>
public sealed record OperationsAnalyticsEvidenceReference
{
    public string SessionId { get; init; } = "";
    public string Fingerprint { get; init; } = "";
    public string RoomId { get; init; } = "";
    public string? UserId { get; init; }
    public required OperationsAnalyticsDanmuSample Sample { get; init; }
}
