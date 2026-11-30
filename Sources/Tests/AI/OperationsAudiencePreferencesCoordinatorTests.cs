using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Tasks;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.AI.Tests;

[Trait("Category", "Integration")]
public sealed class OperationsAudiencePreferencesCoordinatorTests
{
    [Fact]
    public async Task StaleFailureCannotReplaceCancellationOrTouchChildrenBeforeWinningTheRootUpdate()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var root = RunningRoot();
        var failed = Part(root.Id, "Failed");
        failed.ErrorCode = "AI_CALL_LIMIT_REACHED";
        var running = Part(root.Id, "Running", index: 1);
        await fixture.Jobs.InsertManyAsync([root, failed, running], cancellationToken: timeout.Token);

        var gate = new AiExecutionWriteGateContext(fixture.Mongo);
        var earlierReconciliation = Coordinator(fixture, gate).ReconcileAsync(timeout.Token);
        var coordinator = Coordinator(fixture);
        AiAnalysisJob stopping;
        try
        {
            await gate.FirstWriteReached.WaitAsync(timeout.Token);
            Assert.False((await ReadAsync(fixture, running.Id, timeout.Token)).CancelRequested);

            await coordinator.CancelAsync(root.Id, timeout.Token);
            stopping = await ReadAsync(fixture, root.Id, timeout.Token);
            Assert.Equal("Running", stopping.State);
            Assert.Equal("Cancelled", stopping.AudienceStopState);
            Assert.Equal("AI_CANCELLED", stopping.ErrorCode);
            Assert.True(stopping.CancelRequested);
            Assert.True((await ReadAsync(fixture, running.Id, timeout.Token)).CancelRequested);
        }
        finally
        {
            gate.Release();
            await earlierReconciliation;
        }

        var reconciled = await ReadAsync(fixture, root.Id, timeout.Token);
        Assert.Equal(stopping.AudienceStopState, reconciled.AudienceStopState);
        Assert.Equal(stopping.ErrorCode, reconciled.ErrorCode);
        Assert.Equal(stopping.Stages[1], reconciled.Stages[1]);

        await fixture.Execution.MaintainAsync(timeout.Token);
        await coordinator.ReconcileAsync(timeout.Token);

        var cancelled = await ReadAsync(fixture, root.Id, timeout.Token);
        Assert.Equal("Cancelled", cancelled.State);
        Assert.Equal("AI_CANCELLED", cancelled.ErrorCode);
        Assert.Null(cancelled.ActiveKey);
        Assert.Equal("Cancelled", cancelled.Stages[1].State);
        Assert.All(cancelled.Stages.Skip(2), stage => Assert.Equal("Skipped", stage.State));
        Assert.Equal("Cancelled", (await ReadAsync(fixture, running.Id, timeout.Token)).State);
        Assert.Equal("AI_CALL_LIMIT_REACHED", (await ReadAsync(fixture, failed.Id, timeout.Token)).ErrorCode);
    }

    [Fact]
    public async Task ReconciliationCancelsLateQueuedPartsOfClosedAndMissingRoots()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var root = RunningRoot();
        root.State = "Cancelled";
        root.AudienceStopState = "Cancelled";
        root.CancelRequested = true;
        root.ErrorCode = "AI_CANCELLED";
        root.ActiveKey = null;
        root.FinishedAtUtc = DateTime.UtcNow;
        var late = Part(root.Id, "Queued");
        var orphan = Part(Guid.NewGuid().ToString("N"), "Queued");
        await fixture.Jobs.InsertManyAsync([root, late, orphan], cancellationToken: timeout.Token);

        await Coordinator(fixture).ReconcileAsync(timeout.Token);

        var cleaned = await fixture.Jobs.Find(job => job.Id == late.Id || job.Id == orphan.Id).ToListAsync(timeout.Token);
        Assert.Equal(2, cleaned.Count);
        Assert.All(cleaned, part =>
        {
            Assert.Equal("Cancelled", part.State);
            Assert.True(part.CancelRequested);
            Assert.Equal("AI_CANCELLED", part.ErrorCode);
            Assert.Null(part.ActiveKey);
            Assert.NotNull(part.FinishedAtUtc);
        });
        Assert.Equal(root.State, (await ReadAsync(fixture, root.Id, timeout.Token)).State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiagnosticLogFailureDoesNotPreventFinalizingAnUnknownRequest(bool invalidFormat)
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var root = RunningRoot();
        var unknown = Part(root.Id, "Interrupted");
        unknown.ErrorCode = "AI_REQUEST_UNKNOWN";
        unknown.ModelRequests = 1;
        unknown.UnsettledModelRequest = true;
        var queued = Part(root.Id, "Queued", index: 1);
        await fixture.Jobs.InsertManyAsync([root, unknown, queued], cancellationToken: timeout.Token);
        var failure = new AiTaskLogFaultContext(fixture.Mongo, invalidFormat);
        using var logs = new TranscodeWorkerLogStore(failure);
        var events = new TaskEventLogStore(logs, NullLogger<TaskEventLogStore>.Instance);

        await Coordinator(fixture, events: events).ReconcileAsync(timeout.Token);

        Assert.True(failure.LogLookups > 0);
        var interrupted = await ReadAsync(fixture, root.Id, timeout.Token);
        Assert.Equal("Interrupted", interrupted.State);
        Assert.Equal("Interrupted", interrupted.AudienceStopState);
        Assert.Equal("AI_REQUEST_UNKNOWN", interrupted.ErrorCode);
        Assert.Equal("Interrupted", interrupted.Stages[1].State);
        Assert.Null(interrupted.ActiveKey);
        Assert.False(interrupted.Result.IsComplete);
        Assert.Equal("Cancelled", (await ReadAsync(fixture, queued.Id, timeout.Token)).State);
    }

    private static OperationsAudiencePreferencesCoordinator Coordinator(AiMongoFixture fixture, IMongoContext? context = null,
        TaskEventLogStore? events = null)
    {
        var paths = fixture.Workspace.Paths;
        var lockPaths = new AppPaths(paths.DataDirectory, Path.Combine(paths.RecordsDirectory, Guid.NewGuid().ToString("N")));
        return new(context ?? fixture.Mongo, lockPaths, fixture.Settings, null!, TimeProvider.System, events);
    }

    private static AiAnalysisJob RunningRoot()
    {
        var started = DateTime.UtcNow.AddMinutes(-1);
        var root = new AiAnalysisJob
        {
            AudienceCoordinator = true,
            Purpose = AiJobPurposes.AUDIENCE_PREFERENCES,
            State = "Running",
            CreatedAtUtc = started,
            ActiveKey = Guid.NewGuid().ToString("N"),
            Context = new() { Phase = "Analyzing" },
            Stages = OperationsAudiencePreferencesStages.Prepared(started, started, TimeSpan.Zero)
        };
        OperationsAudiencePreferencesStages.Begin(root, OperationsAudiencePreferencesStages.ANALYZING, started);
        return root;
    }

    private static AiAnalysisJob Part(string parentId, string state, int index = 0) => new()
    {
        Purpose = AiJobPurposes.AUDIENCE_PREFERENCES,
        AudienceParentId = parentId,
        AudiencePartIndex = index,
        State = state,
        ActiveKey = state is "Queued" or "Running" ? Guid.NewGuid().ToString("N") : null,
        WorkerId = state == "Running" ? "test-ai-worker" : null,
        LeaseUntilUtc = state == "Running" ? DateTime.UtcNow.AddMinutes(2) : null
    };

    private static Task<AiAnalysisJob> ReadAsync(AiMongoFixture fixture, string id, CancellationToken cancellationToken) =>
        fixture.Jobs.Find(job => job.Id == id).SingleAsync(cancellationToken);
}
