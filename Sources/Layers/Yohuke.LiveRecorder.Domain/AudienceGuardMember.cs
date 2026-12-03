namespace Yohuke.LiveRecorder.Domain;

/// <summary>一个采样批次内的公开榜单用户；缺少的档位或陪伴天数保留未知。</summary>
public sealed class AudienceGuardMember : Entity
{
    public const string COLLECTION = "audience_guard_members";
    public string SnapshotId { get; set; } = "";
    public string Uid { get; set; } = "";
    public string UserName { get; set; } = "";
    public string? AvatarUrl { get; set; }
    public int? GuardLevel { get; set; }
    public int? AccompanyDays { get; set; }
    public int Rank { get; set; }
}
