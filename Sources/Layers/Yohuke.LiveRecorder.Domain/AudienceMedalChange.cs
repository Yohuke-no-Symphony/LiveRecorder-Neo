namespace Yohuke.LiveRecorder.Domain;

/// <summary>两次观测之间有证据支持的粉丝牌变化。</summary>
public sealed record AudienceMedalChange(string Kind, string TargetUid, int? PreviousLevel, int? Level,
    string? PreviousName, string? Name);
