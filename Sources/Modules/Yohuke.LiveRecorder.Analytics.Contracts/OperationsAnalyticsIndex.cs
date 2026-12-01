namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>已归档场次的版本化事实，供跨房间报表按运营日及 UID 重新聚合。</summary>
public sealed record OperationsAnalyticsIndex
{
    public const int CURRENT_SCHEMA_VERSION = 2;

    public int SchemaVersion { get; init; } = CURRENT_SCHEMA_VERSION;
    public string SessionId { get; init; } = "";
    public long RoomId { get; init; }
    public string StreamerId { get; init; } = "";
    public string TimeZone { get; init; } = "UTC";
    public string Fingerprint { get; init; } = "";
    public DateTime? StartedAtUtc { get; init; }
    public int SourceCount { get; init; }
    public int MissingSourceCount { get; init; }
    public int CoverageGaps { get; init; }
    public IReadOnlyList<OperationsAnalyticsIndexRow> Rows { get; init; } = [];
}
