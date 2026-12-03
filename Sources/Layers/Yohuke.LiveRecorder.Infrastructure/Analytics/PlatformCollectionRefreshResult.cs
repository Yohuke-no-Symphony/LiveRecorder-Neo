namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>按主播和采集种类计数，投稿目录及随后统计视为一项。</summary>
public sealed record PlatformCollectionRefreshResult(int Queued, int Skipped);
