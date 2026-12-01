namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>列入某次报表的不可变场次索引。</summary>
public sealed record OperationsAnalyticsReportSource
{
    public string Id { get; init; } = "";
    public string SessionId { get; init; } = "";
    public string Fingerprint { get; init; } = "";
    public string Sha256 { get; init; } = "";
    public long Length { get; init; }
    public DateTime? StartedAtUtc { get; init; }
}
