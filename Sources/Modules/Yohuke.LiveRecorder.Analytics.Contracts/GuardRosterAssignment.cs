namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>分析节点领取的一次公开大航海榜单分页请求，不包含平台账号凭据。</summary>
public sealed record GuardRosterAssignment(string SnapshotId, long RoomId, string StreamerUid, int Page,
    string LeaseToken, DateTime LeaseUntilUtc, double RequestIntervalSeconds, bool RequiresRequestPermit = false)
{
    public const int EXECUTION_VERSION = 1;
    public const int PAGE_SIZE = 30;
    public const int MAX_PAGES = 1000;

    /// <inheritdoc />
    public override string ToString() => $"Guard roster {SnapshotId} page {Page}";
}
