using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsGuardRoomAccumulator(string roomId, OperationsGuardSnapshotReference? snapshot, string status)
{
    private readonly OperationsGuardGroup[] groups = [
        new(null, 0, 0, null, 0, 0), new(1, 0, 0, null, 0, 0), new(2, 0, 0, null, 0, 0), new(3, 0, 0, null, 0, 0)
    ];

    internal void Add(int? guardLevel, OperationsAnalyticsMetrics metrics)
    {
        var index = status == OperationsGuardAnalyticsService.OBSERVED && guardLevel is >= 1 and <= 3 ? guardLevel.Value : 0;
        var group = groups[index];
        groups[index] = group with
        {
            InteractionUsers = group.InteractionUsers + 1,
            PayingUsers = group.PayingUsers + metrics.PayingUsers,
            GuardCount = group.GuardCount + metrics.GuardCount,
            GuardAmount = group.GuardAmount + metrics.GuardAmount
        };
    }

    internal OperationsGuardRoom Build() => new(roomId, snapshot?.SnapshotId, snapshot?.ObservedAtUtc, status,
        groups.Skip(1).Sum(group => group.InteractionUsers),
        status == "Purged" ? [] : groups.Skip(1).Append(groups[0]).Select(group => group with
        {
            PayingRate = group.InteractionUsers > 0 ? (decimal)group.PayingUsers / group.InteractionUsers : null
        }).ToArray());
}
