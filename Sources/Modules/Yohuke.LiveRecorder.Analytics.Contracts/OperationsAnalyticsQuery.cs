using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>指定直播间范围、运营日区间、报表参数和可选的受众 UID，首尾日期均纳入统计。</summary>
public sealed record OperationsAnalyticsQuery
{
    public IReadOnlyList<string> RoomIds { get; init; } = [];
    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }
    public OperationsAnalyticsParameters? Parameters { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Uid { get; init; }
}
