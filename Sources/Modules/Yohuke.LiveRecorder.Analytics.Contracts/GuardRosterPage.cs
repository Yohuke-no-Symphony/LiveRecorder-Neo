namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一次榜单请求的受限结果，失败与有效空榜单分别表达。</summary>
public sealed record GuardRosterPage(string Status, int Page, int? TotalPages, int? TotalCount,
    GuardRosterMember[] Members, string? Error = null, int? RetryAfterSeconds = null)
{
    public const int MAX_MEMBERS = GuardRosterAssignment.PAGE_SIZE + 3;
    public const int MAX_NAME_LENGTH = 128;
}
