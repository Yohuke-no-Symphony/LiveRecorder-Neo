namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>指定主播是否允许采集，以及各采集类型最近状态。</summary>
public sealed record PlatformCollectionStatus(bool Enabled, PlatformCollectionKindStatus[] Kinds);
