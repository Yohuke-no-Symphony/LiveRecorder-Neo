namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>指定报表范围内按 B 站 UID 去重后的个人明细。</summary>
public sealed record OperationsAnalyticsUserDetail
{
    public string Uid { get; init; } = "";
    public string? UserName { get; init; }
    public OperationsAnalyticsUserRoom[] Rooms { get; init; } = [];
    public OperationsAnalyticsMetrics Metrics { get; init; } = new();
    public DateTime? FirstInteractionAtUtc { get; init; }
    public DateTime? FirstRevenueAtUtc { get; init; }
    public Dictionary<int, long> InteractionsByHour { get; init; } = [];
    public OperationsAnalyticsUserActivity? Activity { get; init; }
    public OperationsGuardMembership[] GuardMemberships { get; init; } = [];
}
