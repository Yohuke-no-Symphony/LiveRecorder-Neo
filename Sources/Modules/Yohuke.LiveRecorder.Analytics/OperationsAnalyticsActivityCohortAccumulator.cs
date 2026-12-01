using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsActivityCohortAccumulator
{
    private long users;
    private long activeDays;
    private long activeSessions;
    private long eligibleUsers;
    private long returningUsers;

    internal void Add(OperationsAnalyticsActivityFrequency? frequency, DateOnly completeThrough, int revisitDays)
    {
        users++;
        if (frequency is null)
        {
            return;
        }

        activeDays += frequency.ActiveDays;
        activeSessions += frequency.ActiveSessions;
        var revisit = frequency.Revisit(completeThrough, revisitDays);
        eligibleUsers += revisit.Eligible ? 1 : 0;
        returningUsers += revisit.Returned ? 1 : 0;
    }

    internal OperationsAnalyticsActivityCohort Build() =>
        new(users, activeDays, activeSessions, new(eligibleUsers, returningUsers));
}
