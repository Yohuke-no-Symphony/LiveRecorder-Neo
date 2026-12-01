namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>人群大小、各 UID 的活跃天数及场次总和和可观察回访人数。</summary>
public sealed record OperationsAnalyticsActivityCohort(long Users, long ActiveDays, long ActiveSessions, OperationsAnalyticsRevisit Revisit);
