namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>运营报表固定来源的匿名场次、起点与允许读取的时间范围。</summary>
public sealed record AiAudienceArchiveSource
{
    public string Id { get; init; } = "";
    public string Room { get; init; } = "";
    public DateTime StartedAtUtc { get; init; }
    public double FromMs { get; init; }
    public double ToMs { get; init; }
}
