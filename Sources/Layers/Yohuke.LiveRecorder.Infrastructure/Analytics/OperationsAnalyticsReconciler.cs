using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsReconciler(IMongoContext context, CurrentInstanceStorage instance,
    OperationsAnalyticsScheduler scheduler, OperationsAnalyticsReportService reports, TimeProvider timeProvider,
    OperationsAnalyticsHistoryService history, ILogger<OperationsAnalyticsReconciler> logger) : BackgroundService
{
    private const int PAGE_SIZE = 64;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await ReconcileContinuouslyAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task ReconcileContinuouslyAsync(CancellationToken stoppingToken)
    {
        await instance.WaitForReadyAsync(stoppingToken);
        using var interval = new PeriodicTimer(TimeSpan.FromSeconds(5), timeProvider);
        string? sessionCursor = null;
        string? jobCursor = null;
        var nextRecentScanUtc = DateTime.MinValue;
        do
        {
            try
            {
                var sessions = context.Collection<BroadcastSession>("sessions");
                var jobs = context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);
                var sessionFilter = Builders<BroadcastSession>.Filter.Where(value =>
                    value.EndedAtUtc != null && value.ProjectionReady && !value.IsHidden && !value.IsTrashed);
                var now = timeProvider.GetUtcNow().UtcDateTime;
                await reports.PreparePendingAsync(stoppingToken);
                await history.CleanupPendingAsync(stoppingToken);
                if (now >= nextRecentScanUtc)
                {
                    var recent = await sessions.Find(sessionFilter)
                        .SortByDescending(value => value.EndedAtUtc).Limit(PAGE_SIZE)
                        .Project(value => value.Id).ToListAsync(stoppingToken);
                    await ReconcileAsync(recent, stoppingToken);
                    nextRecentScanUtc = now.AddMinutes(1);
                }

                var sessionPage = sessionCursor is null ? sessionFilter : sessionFilter & Builders<BroadcastSession>.Filter.Gt(value => value.Id, sessionCursor);
                var sessionIds = await sessions.Find(sessionPage)
                    .SortBy(value => value.Id).Limit(PAGE_SIZE).Project(value => value.Id).ToListAsync(stoppingToken);
                await ReconcileAsync(sessionIds, stoppingToken);
                sessionCursor = sessionIds.Count == PAGE_SIZE ? sessionIds[^1] : null;

                var jobFilter = Builders<OperationsAnalyticsJob>.Filter.Ne(value => value.State, "Retired") &
                    Builders<OperationsAnalyticsJob>.Filter.Ne(value => value.Kind, OperationsAnalyticsAssignment.BUILD_REPORT);
                var jobPage = jobCursor is null ? jobFilter : jobFilter & Builders<OperationsAnalyticsJob>.Filter.Gt(value => value.Id, jobCursor);
                var jobIds = await jobs.Find(jobPage)
                    .SortBy(value => value.Id).Limit(PAGE_SIZE).Project(value => value.Id).ToListAsync(stoppingToken);
                if (jobIds.Count > 0)
                {
                    var visible = await sessions.Find(sessionFilter & Builders<BroadcastSession>.Filter.In(value => value.Id, jobIds))
                        .Project(value => value.Id).ToListAsync(stoppingToken);
                    await ReconcileAsync(jobIds.Except(visible, StringComparer.Ordinal), stoppingToken);
                }
                jobCursor = jobIds.Count == PAGE_SIZE ? jobIds[^1] : null;
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Operations analytics discovery will retry ({ErrorType}).", error.GetType().Name);
            }
        } while (await interval.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ReconcileAsync(IEnumerable<string> items, CancellationToken cancellationToken)
    {
        foreach (var sessionId in items)
        {
            try
            {
                await scheduler.ReconcileSessionAsync(sessionId, cancellationToken);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning("Operations analytics archive {SessionId} could not be reconciled ({ErrorType}).", sessionId, error.GetType().Name);
            }
        }
    }
}
