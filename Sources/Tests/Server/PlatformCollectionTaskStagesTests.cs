using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Tests;

/// <summary>覆盖平台任务的真实阶段时点、历史空值及投稿统计批次聚合。</summary>
public sealed class PlatformCollectionTaskStagesTests
{
    private static readonly DateTime CREATED = new(2026, 12, 3, 9, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void FollowerRemainsRunningOnRetryAndRetainsOriginalCollectionStart()
    {
        var job = new PlatformCollectionJob
        {
            Kind = PlatformCollectionAssignment.FOLLOWERS, CreatedAtUtc = CREATED,
            CollectionStartedAtUtc = CREATED.AddSeconds(3), RequestStartedAtUtc = CREATED.AddMinutes(2),
            State = "Queued", Error = "RateLimited"
        };
        var waiting = PlatformCollectionTaskStages.Summarize(job);
        Assert.Equal(new[] { "Preparing", "CollectingFollowers", "Publishing" }, waiting.Select(stage => stage.Id));
        Assert.Equal(new[] { "Completed", "Running", "Pending" }, waiting.Select(stage => stage.State));
        Assert.Equal(3000, waiting[0].ElapsedMs);
        Assert.Equal(job.CollectionStartedAtUtc, waiting[1].StartedAtUtc);
        Assert.Null(waiting[1].Substate);
        Assert.Null(waiting[1].FinishedAtUtc);

        job.State = "Completed";
        job.PublishingStartedAtUtc = CREATED.AddMinutes(3);
        job.FinishedAtUtc = job.PublishedAtUtc = CREATED.AddMinutes(3).AddSeconds(1);
        var completed = PlatformCollectionTaskStages.Summarize(job);
        Assert.All(completed, stage => Assert.Equal("Completed", stage.State));
        Assert.Equal(177000, completed[1].ElapsedMs);
        Assert.Equal(1000, completed[2].ElapsedMs);
    }

    [Fact]
    public void LegacyCompletedStagesRetainMissingTimestamps()
    {
        var legacyFollower = new PlatformCollectionJob
        {
            Kind = PlatformCollectionAssignment.FOLLOWERS, CreatedAtUtc = CREATED, State = "Completed",
            RequestStartedAtUtc = CREATED.AddMinutes(1), FinishedAtUtc = CREATED.AddMinutes(2)
        };
        var followerStages = PlatformCollectionTaskStages.Summarize(legacyFollower);
        Assert.All(followerStages, stage => Assert.Equal("Completed", stage.State));
        Assert.Null(followerStages[0].FinishedAtUtc);
        Assert.Null(followerStages[1].StartedAtUtc);
        Assert.Null(followerStages[1].FinishedAtUtc);
        Assert.Null(followerStages[2].StartedAtUtc);
        Assert.Null(followerStages[2].FinishedAtUtc);

        var guard = new AudienceGuardSnapshot
        {
            CreatedAtUtc = CREATED, ObservedAtUtc = CREATED.AddMinutes(1), State = "Published",
            PublishedAtUtc = CREATED.AddMinutes(2), ExpectedCount = 0
        };
        var guardStages = PlatformCollectionTaskStages.Summarize(guard);
        Assert.All(guardStages, stage => Assert.Equal("Completed", stage.State));
        Assert.Null(guardStages[1].StartedAtUtc);
        Assert.Null(guardStages[2].ElapsedMs);
        Assert.Equal(guard.PublishedAtUtc, guardStages[2].FinishedAtUtc);
        Assert.Equal(0, Assert.Single(guardStages[1].Metrics, metric => metric.Key == "collectedMembers").Value);
    }

    [Theory]
    [InlineData("Failed", "Failed")]
    [InlineData("Unavailable", "Failed")]
    [InlineData("Cancelled", "Cancelled")]
    public void TerminalStateBelongsToTheStageActuallyReached(string jobState, string stageState)
    {
        var job = new PlatformCollectionJob
        {
            Kind = PlatformCollectionAssignment.FOLLOWERS, CreatedAtUtc = CREATED,
            CollectionStartedAtUtc = CREATED.AddSeconds(1), Error = "SourceUnavailable",
            FinishedAtUtc = CREATED.AddSeconds(15), State = jobState
        };
        var duringCollection = PlatformCollectionTaskStages.Summarize(job);
        Assert.Equal(new[] { "Completed", stageState, "Skipped" }, duringCollection.Select(stage => stage.State));
        Assert.Equal(job.FinishedAtUtc, duringCollection[1].FinishedAtUtc);

        job.PublishingStartedAtUtc = CREATED.AddSeconds(12);
        var duringPublication = PlatformCollectionTaskStages.Summarize(job);
        Assert.Equal(new[] { "Completed", "Completed", stageState }, duringPublication.Select(stage => stage.State));
        Assert.Equal(3000, duringPublication[2].ElapsedMs);
    }

    [Fact]
    public void QueuedAndUnstartedCancelledStagesDoNotInventActivity()
    {
        var job = new PlatformCollectionJob { Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY, CreatedAtUtc = CREATED };
        var queued = PlatformCollectionTaskStages.Summarize(job);
        Assert.Equal(new[] { "Waiting", "Pending", "Pending", "Pending" }, queued.Select(stage => stage.State));
        Assert.Empty(queued[1].Metrics);
        Assert.Equal("AwaitingAssignment", queued[0].Substate);
        job.State = "WaitingForAccount";
        Assert.Equal("AccountUnavailable", PlatformCollectionTaskStages.Summarize(job)[0].Substate);
        job.State = "Cancelled";
        job.FinishedAtUtc = CREATED.AddSeconds(5);
        var cancelled = PlatformCollectionTaskStages.Summarize(job);
        Assert.Equal(new[] { "Cancelled", "Skipped", "Skipped", "Skipped" }, cancelled.Select(stage => stage.State));
        Assert.Equal(job.FinishedAtUtc, cancelled[0].FinishedAtUtc);
        Assert.All(cancelled.Skip(1), stage => Assert.Null(stage.StartedAtUtc));
    }

    [Fact]
    public void GuardPagesUseConfirmedWorkAndRemainVisibleDuringRetry()
    {
        var snapshot = new AudienceGuardSnapshot
        {
            CreatedAtUtc = CREATED, State = "Running", CollectionStartedAtUtc = CREATED.AddSeconds(1),
            ExpectedCount = 35, MemberCount = 33, CompletedPages = 1, TotalPages = 2, CollectionWaitReason = "RateLimited"
        };
        var stage = PlatformCollectionTaskStages.Summarize(snapshot, 1, 9)[1];
        Assert.Equal("CollectingGuards", stage.Id);
        Assert.Equal("Running", stage.State);
        Assert.Null(stage.Substate);
        Assert.Equal(50, stage.Progress);
        Assert.Equal(33, Assert.Single(stage.Metrics, metric => metric.Key == "collectedMembers").Value);
        Assert.Equal(1, Assert.Single(stage.Metrics, metric => metric.Key == "completedPages").Value);
        Assert.Equal(2, Assert.Single(stage.Metrics, metric => metric.Key == "totalPages").Value);
    }

    [Fact]
    public void NewlyPublishedVideoWaitsForStatisticsAndEmptyOrLegacyDirectorySkips()
    {
        var job = new PlatformCollectionJob
        {
            Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY, CreatedAtUtc = CREATED, State = "Completed",
            DirectoryComplete = true, PublishedAtUtc = CREATED.AddSeconds(1), ItemCount = 3
        };
        Assert.Equal("Waiting", PlatformCollectionTaskStages.Summarize(job)[3].State);
        job.PublishedAtUtc = null;
        Assert.Equal("Skipped", PlatformCollectionTaskStages.Summarize(job)[3].State);
        job.PublishedAtUtc = CREATED.AddSeconds(1);
        job.ItemCount = 0;
        var stages = PlatformCollectionTaskStages.Summarize(job);
        Assert.Equal("Skipped", stages[3].State);
        Assert.Equal(0, Assert.Single(stages[1].Metrics, metric => metric.Key == "directoryVideos").Value);
    }

    [Theory]
    [InlineData(0, null, "Waiting", "AwaitingAssignment")]
    [InlineData(1, null, "Running", null)]
    [InlineData(1, "RateLimited", "Running", null)]
    [InlineData(1, "AccountUnavailable", "Waiting", "AccountUnavailable")]
    public void CommentStagesDistinguishContinuedWorkFromBlockedAssignments(int completedPages, string? reason,
        string expected, string? expectedReason)
    {
        var job = new PlatformCollectionJob
        {
            Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY, State = "Completed", DirectoryComplete = true,
            CollectVideoComments = true, StatisticsScheduledAtUtc = CREATED
        };
        var batch = new PlatformVideoStatisticsTaskSummary(1, 1, 0, 0, 0, 0, 0, CompletedPages: completedPages, WaitReason: reason);
        var stages = PlatformCollectionTaskStages.Summarize(job, comments: batch, replies: batch);
        Assert.All(stages.Skip(4), stage =>
        {
            Assert.Equal(expected, stage.State);
            Assert.Equal(expectedReason, stage.Substate);
            Assert.Null(stage.FinishedAtUtc);
        });
    }

    [Fact]
    public void SkippedReplyThreadsAreProcessedWithoutAddingCommentsOrFailingTheStage()
    {
        var job = new PlatformCollectionJob
        {
            Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY, State = "Completed", DirectoryComplete = true,
            StatisticsScheduledAtUtc = CREATED
        };
        var replies = new PlatformVideoStatisticsTaskSummary(935, 0, 0, 934, 0, 0, 1, CompletedPages: 934);
        var stage = Assert.Single(PlatformCollectionTaskStages.Summarize(job, replies: replies), item => item.Id == "CollectingVideoReplies");

        Assert.Equal("Completed", stage.State);
        Assert.Null(stage.Error);
        Assert.Equal(935, Assert.Single(stage.Metrics, item => item.Key == "completedThreads").Value);
        Assert.Equal(1, Assert.Single(stage.Metrics, item => item.Key == "skippedThreads").Value);
        Assert.Equal(934, Assert.Single(stage.Metrics, item => item.Key == "completedPages").Value);
        Assert.Equal(0, Assert.Single(stage.Metrics, item => item.Key == "collectedComments").Value);
    }

    [Fact]
    public void CancelledDispatchReportsActualSuccessAndUnqueuedVideosSeparately()
    {
        var job = new PlatformCollectionJob
        {
            Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY, CreatedAtUtc = CREATED, State = "Completed",
            DirectoryComplete = true, PublishedAtUtc = CREATED.AddSeconds(1), ItemCount = 3, StatisticsBatchId = "interrupted",
            StatisticsDispatchCancelledAtUtc = CREATED.AddSeconds(6)
        };
        var batch = new PlatformVideoStatisticsTaskSummary(1, 0, 0, 1, 0, 0, 0, CREATED.AddSeconds(2), CREATED.AddSeconds(4));
        var stage = PlatformCollectionTaskStages.Summarize(job, batch)[3];
        Assert.Equal("Partial", stage.State);
        Assert.Equal(job.StatisticsDispatchCancelledAtUtc, stage.FinishedAtUtc);
        Assert.Equal(1, Assert.Single(stage.Metrics, metric => metric.Key == "successfulVideos").Value);
        Assert.Equal(2, Assert.Single(stage.Metrics, metric => metric.Key == "cancelledVideos").Value);
    }

    [Theory]
    [InlineData(1, 1, 1, 0, 0, 0, "Running")]
    [InlineData(1, 0, 0, 1, 1, 0, "Running")]
    [InlineData(0, 0, 1, 1, 1, 0, "Partial")]
    [InlineData(0, 0, 0, 3, 0, 0, "Failed")]
    [InlineData(0, 0, 0, 0, 3, 0, "Cancelled")]
    [InlineData(0, 0, 2, 0, 0, 1, "Completed")]
    [InlineData(0, 0, 0, 0, 0, 3, "Skipped")]
    public void VideoStatisticsUseCurrentBatchStates(int queued, int running, int succeeded, int failed, int cancelled, int skipped, string state)
    {
        var job = new PlatformCollectionJob
        {
            Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY, CreatedAtUtc = CREATED, State = "Completed",
            DirectoryComplete = true, PublishedAtUtc = CREATED.AddSeconds(1), ItemCount = 3, StatisticsScheduledAtUtc = CREATED.AddSeconds(2)
        };
        var counts = new PlatformVideoStatisticsTaskSummary(3, queued, running, succeeded, failed, cancelled, skipped,
            CREATED.AddSeconds(3), CREATED.AddSeconds(5), Error: "SourceUnavailable");
        var stage = PlatformCollectionTaskStages.Summarize(job, counts)[3];
        var active = state is "Running" or "Waiting";
        Assert.Equal("CollectingVideoStatistics", stage.Id);
        Assert.Equal(state, stage.State);
        Assert.Equal(counts.StartedAtUtc, stage.StartedAtUtc);
        Assert.Equal(active ? null : counts.FinishedAtUtc, stage.FinishedAtUtc);
        Assert.Equal(succeeded + failed + cancelled + skipped,
            Assert.Single(stage.Metrics, metric => metric.Key == "processedVideos").Value);
        Assert.Equal(state is "Partial" or "Failed" ? counts.Error : null, stage.Error);
    }
}
