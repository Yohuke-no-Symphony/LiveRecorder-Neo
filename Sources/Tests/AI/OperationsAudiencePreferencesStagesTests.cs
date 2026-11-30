using Xunit;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Tasks;

namespace Yohuke.LiveRecorder.AI.Tests;

public sealed class OperationsAudiencePreferencesStagesTests
{
    [Fact]
    public void QueuedRootShowsCompletedEvidencePreparationAndPendingWork()
    {
        var time = DateTime.UnixEpoch;
        var elapsed = TimeSpan.FromMilliseconds(125);
        var root = new AiAnalysisJob
        {
            AudienceCoordinator = true,
            Stages = OperationsAudiencePreferencesStages.Prepared(time, time + elapsed, elapsed)
        };

        var stages = TaskSummaryMapper.PublicAiStages(root);

        Assert.Equal(new[] { "Preparing", "Analyzing", "Summarizing", "Reporting" }, stages.Select(stage => stage.Id));
        Assert.Equal(new[] { "Completed", "Waiting", "Pending", "Pending" }, stages.Select(stage => stage.State));
        Assert.Equal(125, stages[0].ElapsedMs);
        Assert.Null(stages[1].StartedAtUtc);
        Assert.Null(stages[1].ElapsedMs);
    }

    [Fact]
    public void AnalysisUsesTheEarliestWorkerStartAndTheLatestWorkerFinish()
    {
        var time = DateTime.UnixEpoch;
        var root = new AiAnalysisJob
        {
            AudienceCoordinator = true,
            Stages = OperationsAudiencePreferencesStages.Prepared(time, time.AddSeconds(1), TimeSpan.FromSeconds(1))
        };
        var first = new AiAnalysisJob
        {
            State = "Running", Progress = 50,
            Stages = [new() { Id = "Analyzing", State = "Running", StartedAtUtc = time.AddSeconds(4) }]
        };
        var second = new AiAnalysisJob
        {
            State = "Completed", Progress = 100,
            Stages = [new() { Id = "Analyzing", State = "Completed", StartedAtUtc = time.AddSeconds(3), FinishedAtUtc = time.AddSeconds(6) }]
        };

        OperationsAudiencePreferencesStages.UpdateAnalysis(root, [first, second], 3, time.AddSeconds(7));
        var analysis = root.Stages[1];

        Assert.Equal("Running", analysis.State);
        Assert.Equal(50, analysis.Progress);
        Assert.Equal(time.AddSeconds(3), analysis.StartedAtUtc);
        Assert.Equal(4000, analysis.ElapsedMs);

        first.Stages[0].FinishedAtUtc = time.AddSeconds(8);
        OperationsAudiencePreferencesStages.FinishAnalysis(root, [first, second], time.AddSeconds(10));

        Assert.Equal("Completed", analysis.State);
        Assert.Equal(100, analysis.Progress);
        Assert.Equal(time.AddSeconds(8), analysis.FinishedAtUtc);
        Assert.Equal(5000, analysis.ElapsedMs);
    }

    [Fact]
    public void StopsTheCurrentStageAndSkipsRemainingWork()
    {
        var time = DateTime.UnixEpoch;
        var root = new AiAnalysisJob
        {
            AudienceCoordinator = true,
            Stages = OperationsAudiencePreferencesStages.Prepared(time, time.AddSeconds(1), TimeSpan.FromSeconds(1))
        };
        OperationsAudiencePreferencesStages.FinishAnalysis(root, [], time.AddSeconds(3));
        OperationsAudiencePreferencesStages.Begin(root, "Summarizing", time.AddSeconds(3));

        OperationsAudiencePreferencesStages.Stop(root, "Failed", "AI_AUDIENCE_RESULT_INVALID", time.AddSeconds(4));

        Assert.Equal(new[] { "Completed", "Completed", "Failed", "Skipped" }, root.Stages.Select(stage => stage.State));
        Assert.Equal("AI_AUDIENCE_RESULT_INVALID", root.Stages[2].ErrorCode);
        Assert.Equal(1000, root.Stages[2].ElapsedMs);
        Assert.Null(root.Stages[3].StartedAtUtc);
        Assert.Null(root.Stages[3].FinishedAtUtc);
    }

    [Fact]
    public void ActiveHistoricalRootRecoversStagesWithoutGuessingOldDurations()
    {
        var root = new AiAnalysisJob { AudienceCoordinator = true, AudienceInput = new(), State = "Running" };
        var part = new AiAnalysisJob { State = "Running", Progress = 25, ModelRequests = 1 };

        OperationsAudiencePreferencesStages.UpdateAnalysis(root, [part], 1, DateTime.UnixEpoch.AddSeconds(10));

        var stages = TaskSummaryMapper.PublicAiStages(root);
        Assert.Equal("Completed", stages[0].State);
        Assert.Equal("Running", stages[1].State);
        Assert.Equal(25, stages[1].Progress);
        Assert.All(stages, stage =>
        {
            Assert.Null(stage.ElapsedMs);
            Assert.Null(stage.StartedAtUtc);
        });
    }
}
