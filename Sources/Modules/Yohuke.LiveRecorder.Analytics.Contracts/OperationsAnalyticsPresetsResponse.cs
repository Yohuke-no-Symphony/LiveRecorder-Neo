namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>个人具名预设和最近一次受理的历史报表条件。</summary>
public sealed record OperationsAnalyticsPresetsResponse(OperationsAnalyticsPreset[] Items, OperationsAnalyticsQuery? LastUsed);
