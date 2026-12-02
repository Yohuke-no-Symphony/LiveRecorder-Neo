namespace Yohuke.LiveRecorder.Domain;

/// <summary>随报表申请保存的勋章新鲜度口径与有归档记录的主播 UID。</summary>
public sealed record OperationsMedalReportContext(int RefreshAfterDays, string[] ArchivedStreamerUids);
