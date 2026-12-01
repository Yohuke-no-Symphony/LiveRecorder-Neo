namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>个人预设所保存的主播范围和分析参数。</summary>
public sealed record OperationsAnalyticsPresetRequest(string Name, IReadOnlyList<string> RoomIds, OperationsAnalyticsParameters Parameters);
