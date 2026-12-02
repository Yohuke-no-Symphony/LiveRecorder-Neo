namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>采样节点取得的一条公开粉丝牌。</summary>
public sealed record AudienceMedalWorkerBadge(string TargetUid, string TargetName, string Name, int Level, bool Wearing);
