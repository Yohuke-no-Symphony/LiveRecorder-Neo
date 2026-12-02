using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>面向运营人员的单次勋章墙观测。</summary>
public sealed record AudienceMedalHistoryItem(string Id, string Uid, DateTime ObservedAtUtc, string Status,
    AudienceMedalBadge[] Medals, AudienceMedalChange[] Changes, string? Error);
