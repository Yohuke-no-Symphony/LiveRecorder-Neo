using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class AnalyticsInteractionObservation
{
    internal string Kind { get; init; } = "";
    internal bool IsTranslation { get; set; }
    internal string UserId { get; set; } = "";
    internal string UserName { get; set; } = "";
    internal long BucketKey { get; init; }
    internal double OffsetMs { get; set; }
    internal AnalyticsDanmuSource? DanmuSource { get; set; }
    internal decimal? RedPocketAmount { get; set; }
    internal RecordedEventEnvelope? SourceEvent { get; set; }
}
