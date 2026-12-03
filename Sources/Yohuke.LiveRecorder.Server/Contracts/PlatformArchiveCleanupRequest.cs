namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>清空一个档案类别或清理指定时刻以前采集的平台数据。</summary>
public sealed record PlatformArchiveCleanupRequest(string Kind, bool All, DateTimeOffset? BeforeUtc, long? ExpectedCount = null);
