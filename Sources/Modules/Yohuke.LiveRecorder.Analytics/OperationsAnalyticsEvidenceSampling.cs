using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsEvidenceSampling(int limit)
{
    private List<(DateOnly Date, OperationsAnalyticsEvidenceReference Reference)> samples = [];

    internal void Add(DateOnly date, OperationsAnalyticsEvidenceReference reference)
    {
        if (limit == 0)
        {
            return;
        }

        samples.Add((date, reference));
        if (samples.Count >= limit * 2)
        {
            samples = BalancedSamples().Take(limit).ToList();
        }
    }

    internal OperationsAnalyticsEvidenceReference[] Build() =>
        BalancedSamples().Take(limit).Select(item => item.Reference).ToArray();

    private IEnumerable<(DateOnly Date, OperationsAnalyticsEvidenceReference Reference)> BalancedSamples()
    {
        var rooms = samples.GroupBy(item => item.Reference.RoomId, StringComparer.Ordinal)
            .OrderBy(room => room.Key, StringComparer.Ordinal)
            .Select(room => ByDate(room).ToArray());
        return RoundRobin(rooms);
    }

    private static IEnumerable<(DateOnly Date, OperationsAnalyticsEvidenceReference Reference)> ByDate(
        IEnumerable<(DateOnly Date, OperationsAnalyticsEvidenceReference Reference)> room)
    {
        var dates = room.GroupBy(item => item.Date).OrderBy(date => date.Key)
            .Select(date => ByHour(date).ToArray());
        return RoundRobin(dates);
    }

    private static IEnumerable<(DateOnly Date, OperationsAnalyticsEvidenceReference Reference)> ByHour(
        IEnumerable<(DateOnly Date, OperationsAnalyticsEvidenceReference Reference)> date)
    {
        var hours = date.GroupBy(item => item.Reference.Sample.LocalHour).OrderBy(hour => hour.Key)
            .Select(hour => hour.OrderBy(item => item.Reference.Sample.OccurredAtUtc)
                .ThenBy(item => item.Reference.SessionId, StringComparer.Ordinal)
                .ThenBy(item => item.Reference.Sample.SourceId, StringComparer.Ordinal)
                .ThenBy(item => item.Reference.Sample.Sequence).ToArray());
        return RoundRobin(hours);
    }

    private static IEnumerable<T> RoundRobin<T>(IEnumerable<T[]> groups)
    {
        var pending = new Queue<(T[] Items, int NextIndex)>(groups.Select(items => (items, 0)));
        while (pending.TryDequeue(out var group))
        {
            yield return group.Items[group.NextIndex];
            var nextIndex = group.NextIndex + 1;
            if (nextIndex < group.Items.Length)
            {
                pending.Enqueue((group.Items, nextIndex));
            }
        }
    }
}
