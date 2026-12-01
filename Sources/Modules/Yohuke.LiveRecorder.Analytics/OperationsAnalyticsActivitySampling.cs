using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsActivitySampling
{
    private const int SAMPLES_PER_KIND = 3;
    private readonly List<OperationsAnalyticsActivitySample> crossRoom = [];
    private readonly List<OperationsAnalyticsActivitySample> continuous = [];

    internal void Add(string kind, OperationsAnalyticsActivityEvent first, OperationsAnalyticsActivityEvent last)
    {
        if (first.BuildReference() is { } firstReference && last.BuildReference() is { } lastReference)
        {
            Add(new(kind, first.Date, firstReference, lastReference));
        }
    }

    internal void Add(OperationsAnalyticsActivitySample sample)
    {
        var samples = sample.Kind == "CrossRoom" ? crossRoom : continuous;
        var existing = samples.FindIndex(item => item.Date == sample.Date && item.First.RoomId == sample.First.RoomId &&
            item.Last.RoomId == sample.Last.RoomId);
        if (existing >= 0)
        {
            if (Compare(sample, samples[existing]) < 0)
            {
                samples[existing] = sample;
            }
            return;
        }
        if (samples.Count < SAMPLES_PER_KIND)
        {
            samples.Add(sample);
            return;
        }

        var sameDay = samples.Count(item => item.Date == sample.Date);
        if (sameDay == 0)
        {
            var repeatedDay = samples.FindLastIndex(item => samples.Count(other => item.Date == other.Date) > 1);
            if (repeatedDay >= 0)
            {
                samples[repeatedDay] = sample;
            }
        }
    }

    internal OperationsAnalyticsActivitySample[] Build() => crossRoom.Concat(continuous)
        .OrderBy(sample => sample.Date)
        .ThenBy(sample => sample.First.Sample.OccurredAtUtc)
        .ThenBy(sample => sample.Kind, StringComparer.Ordinal).ToArray();

    private static int Compare(OperationsAnalyticsActivitySample left, OperationsAnalyticsActivitySample right)
    {
        var leftDuration = left.Last.Sample.OccurredAtUtc - left.First.Sample.OccurredAtUtc;
        var rightDuration = right.Last.Sample.OccurredAtUtc - right.First.Sample.OccurredAtUtc;
        var duration = left.Kind == "CrossRoom" ? leftDuration.CompareTo(rightDuration) : rightDuration.CompareTo(leftDuration);
        return duration != 0 ? duration : left.First.Sample.OccurredAtUtc.CompareTo(right.First.Sample.OccurredAtUtc);
    }
}
