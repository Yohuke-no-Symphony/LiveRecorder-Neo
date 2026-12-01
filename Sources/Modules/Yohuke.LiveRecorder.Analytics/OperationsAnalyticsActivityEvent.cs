using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal readonly record struct OperationsAnalyticsActivityEvent(
    string? UserId, string RoomId, DateOnly Date, DateTime OccurredAtUtc, int LocalHour,
    string SessionId, string Fingerprint, OperationsAnalyticsDanmuFact Fact)
{
    internal OperationsAnalyticsEvidenceReference? BuildReference() =>
        Fact.SourceId is { } sourceId && Fact.Sequence > 0
            ? new()
            {
                SessionId = SessionId,
                Fingerprint = Fingerprint,
                RoomId = RoomId,
                UserId = UserId,
                Sample = new(sourceId, Fact.Sequence, Fact.SourceOffsetMs, OccurredAtUtc, LocalHour)
            }
            : null;
}
