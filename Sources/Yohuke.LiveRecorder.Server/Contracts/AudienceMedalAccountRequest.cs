namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>选择单次勋章墙采集的已绑定账号。</summary>
public sealed record AudienceMedalAccountRequest(string? AccountId, string? WorkerId = null);
