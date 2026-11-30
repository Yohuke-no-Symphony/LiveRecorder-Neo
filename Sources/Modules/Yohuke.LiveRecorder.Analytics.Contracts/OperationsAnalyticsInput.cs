namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>固定运营分析场次的来源、时间和同传口径。</summary>
public sealed record OperationsAnalyticsInput
{
    public string SessionId { get; init; } = "";
    public long RoomId { get; init; }
    public string StreamerId { get; init; } = "";
    public DateTime StartedAtUtc { get; init; }
    public double DurationMs { get; init; }
    public string TimeZone { get; init; } = "UTC";
    public string TranslationPattern { get; init; } = "";
    public string Fingerprint { get; init; } = "";
    public IReadOnlyList<OperationsAnalyticsSource> Sources { get; init; } = [];
}
