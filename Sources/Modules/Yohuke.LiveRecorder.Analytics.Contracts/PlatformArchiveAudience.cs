namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>档案快照中一名观测观众的公开平台数据。</summary>
public sealed record PlatformArchiveAudience(string Uid, int? GuardLevel = null, int? AccompanyDays = null,
    int? MedalLevel = null, string? UserName = null, string? AvatarUrl = null);
