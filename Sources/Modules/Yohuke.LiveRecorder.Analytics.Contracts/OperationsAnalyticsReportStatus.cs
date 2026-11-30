using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一个账号请求的报表进度、覆盖情况和发布结果。</summary>
public sealed record OperationsAnalyticsReportStatus(string Id, string Status, double Progress,
    OperationsAnalyticsCoverage Coverage, OperationsAnalyticsReport? Report = null, string? ErrorCode = null,
    OperationsAnalyticsQuery? Query = null, IReadOnlyList<OperationsAnalyticsRoom>? Rooms = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<OperationsAnalyticsStage>? Stages { get; init; }
}
