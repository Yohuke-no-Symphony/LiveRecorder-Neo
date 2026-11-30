using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed record OperationsAnalyticsArchive(
    OperationsAnalyticsInput Input,
    IReadOnlyDictionary<string, string> SourcePaths,
    string Title);
