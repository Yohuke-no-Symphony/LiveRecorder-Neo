namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsActivityFrequency
{
    private DateOnly? firstDate;
    private DateOnly? lastDate;
    private bool returned;

    internal int ActiveDays { get; private set; }
    internal int ActiveSessions { get; private set; }

    internal void AddSession() => ActiveSessions++;

    internal void AddDay(DateOnly date, int revisitDays)
    {
        if (lastDate == date)
        {
            return;
        }

        firstDate ??= date;
        if (lastDate.HasValue && date.DayNumber - firstDate.Value.DayNumber <= revisitDays)
        {
            returned = true;
        }
        lastDate = date;
        ActiveDays++;
    }

    internal (bool Eligible, bool Returned) Revisit(DateOnly completeThrough, int revisitDays)
    {
        var eligible = firstDate is { } date && completeThrough.DayNumber - date.DayNumber >= revisitDays;
        return (eligible, eligible && returned);
    }
}
