namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>房间大航海分组及其报表观测截止。</summary>
public sealed record OperationsGuardPage(DateTime AsOfUtc, OperationsGuardRoom[] Items, int Page, int PageSize,
    int Total, int? NextPage);
