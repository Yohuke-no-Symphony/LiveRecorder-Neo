using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsMedalStreamerAccumulator
{
    private readonly Dictionary<int, long> levels = [];
    private long users;
    private string streamerName = "";
    private string medalName = "";
    private DateTime nameObservedAt;

    internal void Add(AudienceMedalBadge badge, int band, DateTime observedAt)
    {
        users++;
        levels[band] = levels.GetValueOrDefault(band) + 1;
        if (observedAt >= nameObservedAt)
        {
            streamerName = badge.TargetName;
            medalName = badge.Name;
            nameObservedAt = observedAt;
        }
    }

    internal OperationsMedalStreamer Build(string uid, string scope, long coveredUsers) =>
        new(uid, streamerName, medalName, scope, users, (decimal)users / coveredUsers,
            levels.OrderBy(entry => entry.Key).Select(entry => new OperationsMedalLevelCount(entry.Key, entry.Value)).ToArray());
}
