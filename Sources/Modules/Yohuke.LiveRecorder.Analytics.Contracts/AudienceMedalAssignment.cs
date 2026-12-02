namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>分配给一个分析节点的一次观众勋章墙采样。</summary>
public sealed record AudienceMedalAssignment(string JobId, string Uid, string LeaseToken, DateTime LeaseUntilUtc)
{
    public const int EXECUTION_VERSION = 1;

    /// <inheritdoc />
    public override string ToString() => $"Medal sample {JobId} for {Uid}";
}
