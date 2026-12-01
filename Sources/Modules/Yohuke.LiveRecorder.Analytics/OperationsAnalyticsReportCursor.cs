using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsReportCursor(OperationsAnalyticsIndex index, OperationsAnalyticsRoom room)
{
    private int offset;
    private readonly HashSet<string> speakingUsers = new(StringComparer.Ordinal);

    internal OperationsAnalyticsIndex Index { get; } = index;
    internal OperationsAnalyticsRoom Room { get; } = room;
    internal OperationsAnalyticsIndexRow Row => Index.Rows[offset];
    internal DateTime Minute => Row.MinuteStartUtc is { Kind: DateTimeKind.Utc } minute && minute.Ticks % TimeSpan.TicksPerMinute == 0
        ? minute : throw new InvalidDataException("The index contains an invalid UTC minute.");

    internal bool FirstSpeakingRow() => Row.DanmuCount > 0 && Row.UserId is { } uid && speakingUsers.Add(uid);

    internal bool Advance(DateTime previous)
    {
        offset++;
        if (offset == Index.Rows.Count)
        {
            return false;
        }
        if (Minute < previous)
        {
            throw new InvalidDataException("The index UTC minutes are not ordered.");
        }
        return true;
    }
}
