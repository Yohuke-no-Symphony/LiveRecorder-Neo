namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>当前账号的一份具名报表预设。</summary>
public sealed record OperationsAnalyticsPreset(string Id, string Name, IReadOnlyList<string> RoomIds, OperationsAnalyticsParameters Parameters);
