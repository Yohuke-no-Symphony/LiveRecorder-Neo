using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>两次可见观测之间可以确认的粉丝牌变化。</summary>
public sealed record AudienceMedalComparison(string BeforeId, string AfterId, DateTime BeforeObservedAtUtc,
    DateTime AfterObservedAtUtc, AudienceMedalChange[] Changes, string[] SourceSessionIds);
