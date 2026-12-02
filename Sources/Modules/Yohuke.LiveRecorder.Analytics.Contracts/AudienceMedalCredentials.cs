namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>仅交给当前采样租约所属节点的请求账号。</summary>
public sealed record AudienceMedalCredentials(string AccountUid, string Cookie)
{
    public int? RequestIntervalSeconds { get; init; }

    /// <inheritdoc />
    public override string ToString() => $"Medal sampling account {AccountUid}";
}
