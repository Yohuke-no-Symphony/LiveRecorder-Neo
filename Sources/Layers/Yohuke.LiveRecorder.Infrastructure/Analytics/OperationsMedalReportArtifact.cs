using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed record OperationsMedalReportArtifact(string Fingerprint, string SourceSha256,
    int RefreshAfterDays, string[] ObservationIds, OperationsMedalInsights Insights);
