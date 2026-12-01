using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>从单场分析的统一统计投影生成 AI 可按页查询的分钟指标。</summary>
public static class AiMetricProjection
{
    /// <summary>保留原统计边界和缺测状态，兼容旧录像话题任务的指标形状。</summary>
    public static List<AiMetricBucket> Project(AnalyticsReport report, bool inspectionEnabled = true)
    {
        var translations = report.Translations.Buckets.ToDictionary(bucket => bucket.OffsetMs, bucket => bucket.Count);
        var buckets = report.Buckets.ToDictionary(bucket => bucket.OffsetMs);
        return buckets.Keys.Union(translations.Keys).Order().Select(offset =>
        {
            var bucket = buckets.GetValueOrDefault(offset);
            var from = inspectionEnabled ? Math.Max(report.FromMs, offset) : offset;
            var duration = bucket?.DurationMs ?? Math.Min(offset + OnlineAnalyticsProjection.BUCKET_WIDTH_MS, report.ToMs) - from;
            var observed = bucket?.OnlineObservedMs ?? 0;
            return new AiMetricBucket
            {
                OffsetMs = from, DurationMs = duration, DanmuCount = bucket?.DanmuCount ?? 0,
                TranslationCount = translations.GetValueOrDefault(offset), SuperChatCount = bucket?.SuperChatCount ?? 0,
                SuperChatAmount = bucket?.SuperChatAmount ?? 0, OnlineAverage = bucket?.OnlineAverage, OnlinePeak = bucket?.OnlinePeak,
                OnlineObservedMs = observed, DanmuUsers = inspectionEnabled ? bucket?.DanmuUsers ?? 0 : null,
                ActiveUsers = inspectionEnabled ? bucket?.ActiveUsers ?? 0 : null,
                PayingUsers = inspectionEnabled ? bucket?.PayingUsers ?? 0 : null,
                ObservedAmount = inspectionEnabled ? bucket?.PaidAmount ?? 0 : null,
                GiftAmount = inspectionEnabled ? bucket?.GiftAmount ?? 0 : null,
                GuardAmount = inspectionEnabled ? bucket?.GuardAmount ?? 0 : null,
                OnlineCoverageRate = inspectionEnabled && duration > 0 ? Math.Clamp(observed / duration, 0, 1) : null
            };
        }).ToList();
    }
}
