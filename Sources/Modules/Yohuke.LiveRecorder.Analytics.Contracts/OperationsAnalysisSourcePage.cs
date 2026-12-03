namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>当前仍可访问的冻结场次来源。</summary>
public sealed record OperationsAnalysisSourcePage(IReadOnlyList<OperationsAnalysisSource> Items, int Page, int PageSize,
    int Total, int? NextPage);
