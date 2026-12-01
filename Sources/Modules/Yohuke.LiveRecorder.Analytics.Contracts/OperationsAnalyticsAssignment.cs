namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>固定归档版本的运营分析执行租约。</summary>
public sealed record OperationsAnalyticsAssignment
{
    public const int EXECUTION_VERSION = 3;
    public const string INDEX_SESSION = "IndexSession";
    public const string BUILD_REPORT = "BuildReport";

    public string Kind { get; init; } = INDEX_SESSION;
    public string JobId { get; init; } = "";
    public int Attempt { get; init; }
    public string LeaseToken { get; init; } = "";
    public string Fingerprint { get; init; } = "";

    /// <summary>获取任务的阶段顺序，以及各阶段对应的总进度区间。</summary>
    public static IReadOnlyList<(string Id, double StartProgress, double EndProgress)> GetStageDefinitions(string kind) =>
    [
        ("Preparing", 0, 0.05),
        ("Downloading", 0.05, 0.35),
        (kind == BUILD_REPORT ? "Aggregating" : "Indexing", 0.35, 0.75),
        ("Uploading", 0.75, 0.98),
        ("Reporting", 0.98, 1)
    ];
}
