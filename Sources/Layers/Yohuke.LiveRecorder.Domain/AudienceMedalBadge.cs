namespace Yohuke.LiveRecorder.Domain;

/// <summary>公开墙上可识别归属主播的一枚勋章。</summary>
public sealed record AudienceMedalBadge(string TargetUid, string TargetName, string Name, int Level, bool Wearing);
