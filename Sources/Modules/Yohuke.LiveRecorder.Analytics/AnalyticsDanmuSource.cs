namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed record AnalyticsDanmuSource(string Id, long Sequence, double SourceOffsetMs, double ProjectedOffsetMs);
