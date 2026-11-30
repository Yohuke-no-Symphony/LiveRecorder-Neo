namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一条普通弹幕的来源定位，随场次索引版本一起使用。</summary>
public sealed record OperationsAnalyticsDanmuSample(string SourceId, long Sequence, double SourceOffsetMs, DateTime OccurredAtUtc, int LocalHour);
