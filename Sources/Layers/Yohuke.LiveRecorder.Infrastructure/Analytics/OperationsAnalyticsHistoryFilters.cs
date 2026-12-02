using System.Linq.Expressions;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAnalyticsHistoryFilters
{
    internal const int PAGE_SIZE = 24;
    private static FilterDefinitionBuilder<OperationsAnalyticsJob> Filters => Builders<OperationsAnalyticsJob>.Filter;
    private static readonly Expression<Func<OperationsAnalyticsCoverage, int>>[] CoverageGaps =
    [
        coverage => coverage.MissingSessions,
        coverage => coverage.FailedSessions,
        coverage => coverage.MissingSourceCount,
        coverage => coverage.CoverageGaps
    ];
    private static readonly Func<OperationsAnalyticsCoverage, int>[] ReadCoverageGaps = CoverageGaps.Select(field => field.Compile()).ToArray();
    private static readonly FilterDefinition<OperationsAnalyticsJob> PartialCoverage = Filters.Or(CoverageGaps.Select(field =>
        Filters.Gt(nameof(OperationsAnalyticsJob.ReportCoverage) + "." + ((MemberExpression)field.Body).Member.Name, 0)));

    internal static bool IsPartial(OperationsAnalyticsCoverage coverage) => ReadCoverageGaps.Any(read => read(coverage) > 0);

    internal static int Offset(int page)
    {
        var offset = ((long)page - 1) * PAGE_SIZE;
        if (page < 1 || offset > int.MaxValue)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        return (int)offset;
    }

    internal static FilterDefinition<OperationsAnalyticsJob> Visible(string ownerId, string? type)
    {
        var filter = OperationsAnalyticsHistoryService.Owned(ownerId) &
            Filters.Where(job => job.State != OperationsAnalyticsHistoryService.DELETED_STATE && job.ReportQuery != null);
        return type switch
        {
            null => filter,
            "room" => filter & Filters.Eq(job => job.ReportQuery!.Uid, null),
            "user" => filter & Filters.Ne(job => job.ReportQuery!.Uid, null),
            _ => throw new InfrastructureException(MessageCode.REQUEST_INVALID)
        };
    }

    internal static FilterDefinition<OperationsAnalyticsJob> Build(string ownerId, OperationsAnalyticsHistoryQuery query, DateTime? asOfUtc)
    {
        if (query.StartDate > query.EndDate)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }

        var filter = Visible(ownerId, query.Type);
        if (asOfUtc is { } cutoff)
        {
            filter &= Filters.Lte(job => job.CreatedAtUtc, cutoff);
        }
        if (query.StartDate is { } start)
        {
            filter &= Filters.Gte(job => job.ReportQuery!.StartDate, start);
        }
        if (query.EndDate is { } end)
        {
            filter &= Filters.Lte(job => job.ReportQuery!.EndDate, end);
        }
        if (query.RoomIds is { Length: > 0 } rooms)
        {
            filter &= Filters.AnyIn(job => job.ReportQuery!.RoomIds, OperationsAnalyticsParametersPolicy.NormalizeRooms(rooms));
        }
        if (query.Uids is { Length: > 0 } uids)
        {
            filter &= Filters.In(job => job.ReportQuery!.Uid, uids.Select(OperationsAnalyticsParametersPolicy.NormalizeUid).Distinct().ToArray());
        }
        return query.Status switch
        {
            null => filter,
            "InProgress" => filter & Filters.In(job => job.State, ["WaitingForIndex", "WaitingForWorker", "Queued", "Running"]),
            "Completed" => filter & Filters.Eq(job => job.State, "Completed") & !PartialCoverage,
            "Partial" => filter & Filters.Eq(job => job.State, "Completed") & PartialCoverage,
            "Empty" or "Failed" or "Stale" => filter & Filters.Eq(job => job.State, query.Status),
            _ => throw new InfrastructureException(MessageCode.REQUEST_INVALID)
        };
    }
}
