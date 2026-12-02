namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>可筛选的历史直播间或受众及此次搜索命中的显示身份。</summary>
public sealed record OperationsAnalyticsHistoryFilterOption(string Id, string? Name, string? AvatarUrl);
