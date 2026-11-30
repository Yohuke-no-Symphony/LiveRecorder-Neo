namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>报表选定场次、已建索引场次和事件归档的覆盖情况。</summary>
public sealed record OperationsAnalyticsCoverage
{
    public int SelectedSessions { get; init; }
    public int IndexedSessions { get; init; }
    public int PendingSessions { get; init; }
    public int MissingSessions { get; init; }
    public int FailedSessions { get; init; }
    public int SourceCount { get; init; }
    public int MissingSourceCount { get; init; }
    public int CoverageGaps { get; init; }
}
