using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>根据普通弹幕的分钟统计选择讨论热点或常态对照。</summary>
public static class AiHotspotSelection
{
    private const double MINUTE_MS = OnlineAnalyticsProjection.BUCKET_WIDTH_MS;

    /// <summary>按发言人数、弹幕量和时间选择场次范围内的可调查窗口。</summary>
    public static IReadOnlyList<AiHotspotWindow> Find(string sourceId, IReadOnlyList<AiMetricBucket> buckets,
        double fromMs, double toMs, bool baseline, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (fromMs >= toMs)
        {
            return [];
        }
        var speaking = buckets.Where(bucket => bucket.DanmuCount > 0 && bucket.DurationMs > 0 &&
            bucket.OffsetMs < toMs && bucket.OffsetMs + bucket.DurationMs > fromMs);
        if (baseline)
        {
            return FindBaselines(sourceId, speaking, fromMs, toMs, cancellationToken);
        }

        var selected = new List<AiHotspotWindow>();
        var occupied = new SortedSet<(double EndMs, double StartMs)>();
        foreach (var bucket in Rank(speaking))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var window = Around(sourceId, bucket, fromMs, toMs);
            using var neighbor = occupied.GetViewBetween((window.FromMs, double.PositiveInfinity),
                (double.PositiveInfinity, double.PositiveInfinity)).GetEnumerator();
            if (neighbor.MoveNext() && neighbor.Current.StartMs < window.ToMs)
            {
                continue;
            }
            occupied.Add((window.ToMs, window.FromMs));
            selected.Add(window);
        }
        return selected;
    }

    private static List<AiHotspotWindow> FindBaselines(string sourceId, IEnumerable<AiMetricBucket> speaking,
        double fromMs, double toMs, CancellationToken cancellationToken)
    {
        var selected = new List<AiHotspotWindow>();
        const int segmentMs = AiAnalysisSnapshot.SEGMENT_DURATION_MS;
        foreach (var segment in speaking.GroupBy(bucket => Math.Floor(bucket.OffsetMs / segmentMs)).OrderBy(group => group.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = Math.Max(fromMs, segment.Key * segmentMs);
            var end = Math.Min(toMs, (segment.Key + 1) * segmentMs);
            var hottest = Around(sourceId, Rank(segment).First(), start, end);
            var typical = segment.Where(bucket => bucket.OffsetMs >= hottest.ToMs || bucket.OffsetMs + bucket.DurationMs <= hottest.FromMs)
                .OrderBy(bucket => bucket.DanmuUsers ?? 0).ThenBy(bucket => bucket.DanmuCount).ThenBy(bucket => bucket.OffsetMs).ToArray();
            if (typical.Length == 0)
            {
                continue;
            }

            var bucket = typical[(typical.Length - 1) / 2];
            var offset = Math.Max(start, bucket.OffsetMs);
            selected.Add(new(sourceId, offset, Math.Min(end, bucket.OffsetMs + bucket.DurationMs), offset,
                bucket.DanmuUsers ?? 0, bucket.DanmuCount));
        }
        return selected;
    }

    private static IOrderedEnumerable<AiMetricBucket> Rank(IEnumerable<AiMetricBucket> buckets) =>
        buckets.OrderByDescending(bucket => bucket.DanmuUsers ?? 0).ThenByDescending(bucket => bucket.DanmuCount)
            .ThenBy(bucket => bucket.OffsetMs);

    private static AiHotspotWindow Around(string sourceId, AiMetricBucket bucket, double fromMs, double toMs) =>
        new(sourceId, Math.Max(fromMs, bucket.OffsetMs - MINUTE_MS),
            Math.Min(toMs, bucket.OffsetMs + bucket.DurationMs + MINUTE_MS), Math.Max(fromMs, bucket.OffsetMs),
            bucket.DanmuUsers ?? 0, bucket.DanmuCount);
}
