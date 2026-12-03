namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>平台公开榜单中的用户及当次可观测的大航海档位、陪伴天数。</summary>
public sealed record GuardRosterMember(string Uid, string UserName, int? GuardLevel, int? AccompanyDays, int Rank,
    string? AvatarUrl = null);
