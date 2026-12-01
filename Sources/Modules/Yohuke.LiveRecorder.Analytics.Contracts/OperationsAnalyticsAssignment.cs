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
}
