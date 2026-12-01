using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsActivityUserAccumulator
{
    internal static IReadOnlyList<int> ContinuousBandStarts { get; } = [0, 15, 30, 60, 120, 240];

    private readonly Dictionary<string, OperationsAnalyticsActivityFrequency> rooms = new(StringComparer.Ordinal);
    private readonly OperationsAnalyticsActivitySampling samples = new();
    private readonly long[] continuousBuckets = new long[ContinuousBandStarts.Count];
    private OperationsAnalyticsActivityEvent? firstInSegment;
    private OperationsAnalyticsActivityEvent? lastInSegment;
    private double longestContinuousDurationMs;

    internal OperationsAnalyticsActivityFrequency Frequency { get; } = new();
    internal IReadOnlyList<long> ContinuousBuckets => continuousBuckets;
    internal Dictionary<string, OperationsAnalyticsActivityEvent> RecentByRoom { get; } = new(StringComparer.Ordinal);
    internal HashSet<(string RoomId, string OtherRoomId)> RoomPairs { get; } = [];
    internal int SpeakingRooms => rooms.Count;

    internal OperationsAnalyticsActivityFrequency? RoomFrequency(string roomId) => rooms.GetValueOrDefault(roomId);

    internal void AddSession(string roomId)
    {
        Frequency.AddSession();
        GetRoom(roomId).AddSession();
    }

    internal void AddDanmu(OperationsAnalyticsActivityEvent item, int revisitDays, TimeSpan continuousGap)
    {
        Frequency.AddDay(item.Date, revisitDays);
        GetRoom(item.RoomId).AddDay(item.Date, revisitDays);
        if (lastInSegment is { } last && (item.Date != last.Date || item.OccurredAtUtc - last.OccurredAtUtc > continuousGap))
        {
            FinishSegment();
        }

        firstInSegment ??= item;
        lastInSegment = item;
    }

    internal void AddCrossRoom((string RoomId, string OtherRoomId) pair,
        OperationsAnalyticsActivityEvent first, OperationsAnalyticsActivityEvent last)
    {
        if (RoomPairs.Add(pair))
        {
            samples.Add("CrossRoom", first, last);
        }
    }

    internal OperationsAnalyticsUserActivity Build(DateOnly completeThrough, int revisitDays)
    {
        FinishSegment();
        var revisit = Frequency.Revisit(completeThrough, revisitDays);
        return new()
        {
            ActiveDays = Frequency.ActiveDays,
            ActiveSessions = Frequency.ActiveSessions,
            RevisitEligible = revisit.Eligible,
            Returned = revisit.Returned,
            HasShortRoomOverlap = RoomPairs.Count > 0,
            ContinuousSegments = continuousBuckets.Sum(),
            LongestContinuousDurationMs = longestContinuousDurationMs
        };
    }

    internal OperationsAnalyticsActivitySample[] BuildSamples() => samples.Build();

    private void FinishSegment()
    {
        if (firstInSegment is { } first && lastInSegment is { } last && last.OccurredAtUtc > first.OccurredAtUtc)
        {
            var duration = last.OccurredAtUtc - first.OccurredAtUtc;
            for (var band = ContinuousBandStarts.Count - 1; band >= 0; band--)
            {
                if (duration.TotalMinutes >= ContinuousBandStarts[band])
                {
                    continuousBuckets[band]++;
                    break;
                }
            }
            longestContinuousDurationMs = Math.Max(longestContinuousDurationMs, duration.TotalMilliseconds);
            samples.Add("Continuous", first, last);
        }
        firstInSegment = null;
        lastInSegment = null;
    }

    private OperationsAnalyticsActivityFrequency GetRoom(string roomId)
    {
        if (!rooms.TryGetValue(roomId, out var room))
        {
            room = new();
            rooms.Add(roomId, room);
        }
        return room;
    }
}
