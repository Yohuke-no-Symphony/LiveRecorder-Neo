using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Xunit;

namespace Yohuke.LiveRecorder.AI.Tests;

/// <summary>在独立文件锁目录和共享 MongoDB 下验证 AI 检查点与租约的并发写入。</summary>
[Trait("Category", "Integration")]
public sealed class AiExecutionWriteRaceTests
{
    /// <summary>续租从旧检查点开始时，仍保留之后已经结算的请求和对话。</summary>
    [Fact]
    public async Task StaleRenewalExtendsLeaseWithoutRollingBackSettledCheckpoint()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (workerId, assignment, settlement) = await ReserveSixthRequestAsync(fixture, cancellation.Token);
        await fixture.Jobs.UpdateOneAsync(value => value.Id == assignment.JobId,
            Builders<AiAnalysisJob>.Update.Set(value => value.LeaseUntilUtc, DateTime.UtcNow.AddSeconds(45))
                .Unset(value => value.ExecutionRevision), cancellationToken: cancellation.Token);

        var gate = new AiExecutionWriteGateContext(fixture.Mongo);
        var renewal = AnotherService(fixture, gate).RenewAsync(workerId, Progress(assignment), cancellation.Token);
        AiAnalysisJob committed;
        try
        {
            await gate.FirstWriteReached.WaitAsync(cancellation.Token);
            var ack = await SubmitAsync(fixture.Execution, workerId, assignment, settlement, cancellation.Token);
            Assert.Equal(13, ack.Sequence);
            committed = await LoadAsync(fixture, assignment, cancellation.Token);
        }
        finally
        {
            gate.Release();
            await renewal;
        }

        Assert.True(await renewal);
        var renewed = await LoadAsync(fixture, assignment, cancellation.Token);
        Assert.True(renewed.LeaseUntilUtc > committed.LeaseUntilUtc);
        await AssertCheckpointAsync(fixture, workerId, assignment, settlement, committed, renewed, cancellation.Token);

        var nextToken = Guid.NewGuid().ToString("N");
        var recovered = await fixture.Execution.RecoverAsync(workerId,
            new() { JobId = assignment.JobId, Attempt = assignment.Attempt, LeaseToken = assignment.LeaseToken, NextLeaseToken = nextToken },
            new() { JobId = assignment.JobId, Attempt = assignment.Attempt, Sequence = 14, ModelRequests = 7, HasDispatchedRequest = false },
            cancellation.Token);
        Assert.Equal("Resume", recovered.Disposition);
        var stale = await Assert.ThrowsAsync<InfrastructureException>(() =>
            SubmitAsync(fixture.Execution, workerId, assignment, settlement, cancellation.Token));
        Assert.Equal("AI_LEASE_LOST", stale.Code);
        var resumedAssignment = assignment with { LeaseToken = nextToken };
        var resumed = await LoadAsync(fixture, resumedAssignment, cancellation.Token);
        await AssertCheckpointAsync(fixture, workerId, resumedAssignment, settlement, committed, resumed, cancellation.Token);
    }

    /// <summary>并发写入同一序号时只确认胜出的内容，并保留该内容对应的文件。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentSameSequenceKeepsWinningMemory(bool identical)
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (workerId, assignment, winningCheckpoint) = await ReserveSixthRequestAsync(fixture, cancellation.Token);
        var competingCheckpoint = identical ? winningCheckpoint : winningCheckpoint with
        {
            Execution = winningCheckpoint.Execution with { PromptTokens = 11000 },
            Memory = Memory(winningCheckpoint.Execution, 13, """["competing settlement"]""")
        };
        var winnerGate = new AiExecutionWriteGateContext(fixture.Mongo);
        var competitorGate = new AiExecutionWriteGateContext(fixture.Mongo);
        var winner = SubmitAsync(AnotherService(fixture, winnerGate), workerId, assignment, winningCheckpoint, cancellation.Token);
        Task<AiCheckpointAcknowledgement>? competitor = null;
        AiCheckpointAcknowledgement winningAck;
        AiAnalysisJob committed;
        Exception? competingError = null;
        try
        {
            await winnerGate.FirstWriteReached.WaitAsync(cancellation.Token);
            competitor = SubmitAsync(AnotherService(fixture, competitorGate), workerId, assignment, competingCheckpoint, cancellation.Token);
            await competitorGate.FirstWriteReached.WaitAsync(cancellation.Token);
            winnerGate.Release();
            winningAck = await winner;
            committed = await LoadAsync(fixture, assignment, cancellation.Token);
        }
        finally
        {
            winnerGate.Release();
            competitorGate.Release();
            if (competitor is { } pendingCompetitor)
            {
                competingError = await Record.ExceptionAsync(() => pendingCompetitor);
            }
            await Record.ExceptionAsync(() => winner);
        }

        Assert.Equal(13, winningAck.Sequence);
        if (identical)
        {
            Assert.Null(competingError);
            Assert.Equal(winningAck, await competitor!);
        }
        else
        {
            var conflict = Assert.IsType<InfrastructureException>(competingError);
            Assert.Equal(409, conflict.StatusCode);
            Assert.Equal("AI_JOB_CONFLICT", conflict.Code);
        }

        var current = await LoadAsync(fixture, assignment, cancellation.Token);
        await AssertCheckpointAsync(fixture, workerId, assignment, winningCheckpoint, committed, current, cancellation.Token);
    }

    /// <summary>数据库已经提交时，从持久检查点重新确认丢失的写入应答。</summary>
    [Fact]
    public async Task LostMongoAcknowledgementConfirmsCommittedSequenceAndMemory()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (workerId, assignment, settlement) = await ReserveSixthRequestAsync(fixture, cancellation.Token);
        var fault = new AiExecutionWriteGateContext(fixture.Mongo, loseAcknowledgement: true);
        fault.Release();

        var ack = await SubmitAsync(AnotherService(fixture, fault), workerId, assignment, settlement, cancellation.Token);
        Assert.True(fault.FirstWriteReached.IsCompletedSuccessfully);
        Assert.Equal(13, ack.Sequence);
        var committed = await LoadAsync(fixture, assignment, cancellation.Token);
        var retry = await SubmitAsync(fixture.Execution, workerId, assignment, settlement, cancellation.Token);
        Assert.Equal(ack, retry);
        var current = await LoadAsync(fixture, assignment, cancellation.Token);
        await AssertCheckpointAsync(fixture, workerId, assignment, settlement, committed, current, cancellation.Token);
    }

    /// <summary>续租写入落在过期处理之后时，不会重新激活任务或清除待确认的请求。</summary>
    [Fact]
    public async Task DelayedRenewalCannotResurrectExpiredExecution()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (workerId, assignment, _) = await ReserveSixthRequestAsync(fixture, cancellation.Token);
        var reserved = await LoadAsync(fixture, assignment, cancellation.Token);
        var gate = new AiExecutionWriteGateContext(fixture.Mongo);
        var renewal = AnotherService(fixture, gate).RenewAsync(workerId, Progress(assignment), cancellation.Token);
        try
        {
            await gate.FirstWriteReached.WaitAsync(cancellation.Token);
            await fixture.Jobs.UpdateOneAsync(value => value.Id == assignment.JobId,
                Builders<AiAnalysisJob>.Update.Set(value => value.LeaseUntilUtc, DateTime.UtcNow.AddSeconds(-1)),
                cancellationToken: cancellation.Token);
            await fixture.Execution.MaintainAsync(cancellation.Token);
        }
        finally
        {
            gate.Release();
            await renewal;
        }

        Assert.False(await renewal);
        var expired = await LoadAsync(fixture, assignment, cancellation.Token);
        Assert.Equal("Interrupted", expired.State);
        Assert.Equal("AI_PROCESS_INTERRUPTED", expired.ErrorCode);
        Assert.Null(expired.LeaseUntilUtc);
        Assert.False(expired.RequestInFlight);
        Assert.True(expired.UnsettledModelRequest);
        Assert.Equal(reserved.ReservedTokens, expired.UnsettledReservedTokens);
        Assert.Equal(reserved.ModelRequests, expired.ModelRequests);
        Assert.Equal(reserved.CheckpointSequence, expired.CheckpointSequence);
        Assert.Equal(reserved.CheckpointHash, expired.CheckpointHash);
        Assert.Equal(reserved.Context.ConversationPath, expired.Context.ConversationPath);
        Assert.True(File.Exists(Path.Combine(fixture.Workspace.Paths.DataDirectory, expired.Context.ConversationPath!)));
    }

    /// <summary>维护写入时重新检查租期，保留同时变为有效的同一租约。</summary>
    [Fact]
    public async Task ExpirationChecksTheCurrentDeadlineBeforeInterrupting()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (_, assignment, _) = await ReserveSixthRequestAsync(fixture, cancellation.Token);
        await fixture.Jobs.UpdateOneAsync(value => value.Id == assignment.JobId,
            Builders<AiAnalysisJob>.Update.Set(value => value.LeaseUntilUtc, DateTime.UtcNow.AddSeconds(-1)),
            cancellationToken: cancellation.Token);
        var gate = new AiExecutionWriteGateContext(fixture.Mongo);
        var expiration = AnotherService(fixture, gate).MaintainAsync(cancellation.Token);
        AiAnalysisJob renewed;
        try
        {
            await gate.FirstWriteReached.WaitAsync(cancellation.Token);
            await fixture.Jobs.UpdateOneAsync(value => value.Id == assignment.JobId,
                Builders<AiAnalysisJob>.Update.Max(value => value.LeaseUntilUtc, DateTime.UtcNow.AddSeconds(90)),
                cancellationToken: cancellation.Token);
            renewed = await LoadAsync(fixture, assignment, cancellation.Token);
        }
        finally
        {
            gate.Release();
            await expiration;
        }

        var current = await LoadAsync(fixture, assignment, cancellation.Token);
        Assert.Equal("Running", current.State);
        Assert.Equal(renewed.LeaseUntilUtc, current.LeaseUntilUtc);
        Assert.Equal(renewed.ExecutionRevision, current.ExecutionRevision);
        Assert.Equal(renewed.ReservedTokens, current.ReservedTokens);
        Assert.True(current.RequestInFlight);
    }

    /// <summary>取消先于检查点提交时，候选文件不会改写取消状态或已引用的上下文。</summary>
    [Fact]
    public async Task CancellationFencesConcurrentCheckpointAndKeepsCommittedMemory()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (workerId, assignment, settlement) = await ReserveSixthRequestAsync(fixture, cancellation.Token);
        var committed = await LoadAsync(fixture, assignment, cancellation.Token);
        var gate = new AiExecutionWriteGateContext(fixture.Mongo);
        var checkpoint = SubmitAsync(AnotherService(fixture, gate), workerId, assignment, settlement, cancellation.Token);
        Exception? rejected;
        try
        {
            await gate.FirstWriteReached.WaitAsync(cancellation.Token);
            await fixture.Service().CancelAsync(assignment.JobId, cancellation.Token);
            await fixture.Execution.MaintainAsync(cancellation.Token);
        }
        finally
        {
            gate.Release();
            rejected = await Record.ExceptionAsync(() => checkpoint);
        }

        Assert.Equal("AI_LEASE_LOST", Assert.IsType<InfrastructureException>(rejected).Code);
        var current = await LoadAsync(fixture, assignment, cancellation.Token);
        Assert.Equal("Cancelled", current.State);
        Assert.Equal(committed.CheckpointSequence, current.CheckpointSequence);
        Assert.Equal(committed.Context.ConversationPath, current.Context.ConversationPath);
        var contextFile = Path.Combine(fixture.Workspace.Paths.DataDirectory, current.Context.ConversationPath!);
        Assert.Equal(contextFile, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(contextFile)!, "*.json")));
    }

    /// <summary>恢复证明重放只读取当前许可，合法证明和不同的旧令牌都不会改写较新的请求。</summary>
    [Fact]
    public async Task ReplayedRecoveryPreservesNewerReservation()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (workerId, assignment, settlement) = await ReserveSixthRequestAsync(fixture, cancellation.Token);
        var request = new WorkerJobRecoveryRequest
        {
            JobId = assignment.JobId,
            Attempt = assignment.Attempt,
            LeaseToken = assignment.LeaseToken,
            NextLeaseToken = Guid.NewGuid().ToString("N")
        };
        var local = new AiRecoveryCheckpoint
        {
            JobId = assignment.JobId,
            Attempt = assignment.Attempt,
            Sequence = 12,
            ModelRequests = 6,
            HasDispatchedRequest = false
        };

        var recovery = await fixture.Execution.RecoverAsync(workerId, request, local, cancellation.Token);
        Assert.Equal("Resume", recovery.Disposition);
        var renewedAssignment = assignment with { LeaseToken = request.NextLeaseToken };
        var newReservation = settlement with
        {
            Execution = settlement.Execution with { RequestInFlight = true, ReservedTokens = 350 },
            Memory = Memory(settlement.Execution, 13, """["new reservation"]""")
        };
        var ack = await SubmitAsync(fixture.Execution, workerId, renewedAssignment, newReservation, cancellation.Token);
        Assert.Equal(13, ack.Sequence);
        var committed = await LoadAsync(fixture, renewedAssignment, cancellation.Token);

        var second = AnotherService(fixture, fixture.Mongo);
        var rejected = await second.RecoverAsync(workerId, request with { LeaseToken = Guid.NewGuid().ToString("N") }, local, cancellation.Token);
        Assert.Equal("Rejected", rejected.Disposition);
        var repeated = await second.RecoverAsync(workerId, request, local, cancellation.Token);
        Assert.Equal(recovery.Disposition, repeated.Disposition);
        Assert.Equal("Running", repeated.State);
        var current = await LoadAsync(fixture, renewedAssignment, cancellation.Token);
        Assert.Equal(committed.LeaseTokenHash, current.LeaseTokenHash);
        await AssertCheckpointAsync(fixture, workerId, renewedAssignment, newReservation, committed, current, cancellation.Token);

        await fixture.Jobs.UpdateOneAsync(value => value.Id == assignment.JobId,
            Builders<AiAnalysisJob>.Update.Set(value => value.LeaseUntilUtc, DateTime.UtcNow.AddSeconds(-1)),
            cancellationToken: cancellation.Token);
        var latest = await second.RecoverAsync(workerId, request, local, cancellation.Token);
        Assert.Equal("Rejected", latest.Disposition);
        Assert.Equal("Interrupted", latest.State);
        var interrupted = await LoadAsync(fixture, renewedAssignment, cancellation.Token);
        Assert.Equal("AI_REQUEST_UNKNOWN", interrupted.ErrorCode);
        Assert.Equal(committed.CheckpointSequence, interrupted.CheckpointSequence);
        Assert.Equal(committed.Context.ConversationPath, interrupted.Context.ConversationPath);
        Assert.Equal(committed.ReservedTokens, interrupted.UnsettledReservedTokens);
    }

    /// <summary>恢复若与结算竞争，应重新判断最新检查点和本地未派发请求。</summary>
    [Fact]
    public async Task RecoveryRetriesAgainstCheckpointThatWonTheWriteRace()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (workerId, assignment, settlement) = await ReserveSixthRequestAsync(fixture, cancellation.Token);
        var nextToken = Guid.NewGuid().ToString("N");
        var gate = new AiExecutionWriteGateContext(fixture.Mongo);
        var recovery = AnotherService(fixture, gate).RecoverAsync(workerId,
            new() { JobId = assignment.JobId, Attempt = assignment.Attempt, LeaseToken = assignment.LeaseToken, NextLeaseToken = nextToken },
            new() { JobId = assignment.JobId, Attempt = assignment.Attempt, Sequence = 14, ModelRequests = 7, HasDispatchedRequest = false },
            cancellation.Token);
        AiAnalysisJob committed;
        try
        {
            await gate.FirstWriteReached.WaitAsync(cancellation.Token);
            var ack = await SubmitAsync(fixture.Execution, workerId, assignment, settlement, cancellation.Token);
            Assert.Equal(13, ack.Sequence);
            committed = await LoadAsync(fixture, assignment, cancellation.Token);
        }
        finally
        {
            gate.Release();
            await recovery;
        }

        var restored = await recovery;
        Assert.Equal("Resume", restored.Disposition);
        var resumedAssignment = assignment with { LeaseToken = nextToken };
        var resumed = await LoadAsync(fixture, resumedAssignment, cancellation.Token);
        await AssertCheckpointAsync(fixture, workerId, resumedAssignment, settlement, committed, resumed, cancellation.Token);
    }

    /// <summary>恢复确认丢失且租约到期后，已有响应仍可用原轮转令牌补报。</summary>
    [Fact]
    public async Task ExpiredRecoveryReplayPreservesKnownResponsePermission()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (workerId, assignment, _) = await ReserveSixthRequestAsync(fixture, cancellation.Token);
        var request = new WorkerJobRecoveryRequest
        {
            JobId = assignment.JobId, Attempt = assignment.Attempt, LeaseToken = assignment.LeaseToken, NextLeaseToken = Guid.NewGuid().ToString("N")
        };
        var local = new AiRecoveryCheckpoint
        {
            JobId = assignment.JobId, Attempt = assignment.Attempt, Sequence = 12, ModelRequests = 6,
            HasDispatchedRequest = true, HasKnownResponse = true
        };
        Assert.Equal("ReportOnly", (await fixture.Execution.RecoverAsync(workerId, request, local, cancellation.Token)).Disposition);
        await fixture.Jobs.UpdateOneAsync(value => value.Id == assignment.JobId,
            Builders<AiAnalysisJob>.Update.Set(value => value.LeaseUntilUtc, DateTime.UtcNow.AddSeconds(-1)),
            cancellationToken: cancellation.Token);
        await fixture.Execution.MaintainAsync(cancellation.Token);
        var expired = await LoadAsync(fixture, assignment, cancellation.Token);
        Assert.Equal("Interrupted", expired.State);
        Assert.True(expired.UnsettledModelRequest);

        var replay = await fixture.Execution.RecoverAsync(workerId, request, local, cancellation.Token);
        Assert.Equal("ReportOnly", replay.Disposition);
        var resumed = await LoadAsync(fixture, assignment, cancellation.Token);
        Assert.Equal("Running", resumed.State);
        Assert.Equal(expired.LeaseTokenHash, resumed.LeaseTokenHash);
        Assert.Equal(expired.ModelRequests, resumed.ModelRequests);
        Assert.Equal(expired.EstimatedTokens, resumed.EstimatedTokens);
        Assert.Equal(expired.UnsettledReservedTokens, resumed.UnsettledReservedTokens);
        Assert.Equal(expired.CheckpointSequence, resumed.CheckpointSequence);
    }

    private static async Task<(string WorkerId, AiAssignment Assignment, AiExecutionCheckpoint Settlement)> ReserveSixthRequestAsync(
        AiMongoFixture fixture, CancellationToken cancellationToken)
    {
        var session = await fixture.SeedAsync();
        await fixture.Service().CreateAsync(session.Id, "user", "", AiJobPurposes.LIVE_MARKERS, false, cancellationToken);
        var worker = await fixture.RegisterNodeAsync(cancellationToken);
        var heartbeat = await fixture.Scheduler.HeartbeatAsync(worker.Id, new()
        {
            AppliedConfigurationRevision = worker.ConfigurationRevision,
            Capabilities = new() { AiExecutionVersion = AiAudiencePreferencesInput.INSPECTION_EXECUTION_VERSION },
            Telemetry = new() { FreeBytes = long.MaxValue }
        }, cancellationToken);
        var assignment = Assert.Single(heartbeat.AiAssignments);
        var specification = await fixture.Execution.GetExecutionAsync(worker.Id, assignment.JobId, assignment.Attempt, assignment.LeaseToken,
            cancellationToken);
        for (var sequence = 1; sequence < 12; sequence++)
        {
            await SubmitAsync(fixture.Execution, worker.Id, assignment, new() { Sequence = sequence, Execution = specification.Execution },
                cancellationToken);
        }

        var reserved = specification.Execution with
        {
            Progress = 60,
            ModelRequests = 6,
            ToolCalls = 5,
            PromptTokens = 9000,
            CompletionTokens = 300,
            RequestInFlight = true,
            ReservedTokens = 1050
        };
        var reservationAck = await SubmitAsync(fixture.Execution, worker.Id, assignment,
            new() { Sequence = 12, Execution = reserved, Memory = Memory(reserved, 12, """["sixth request"]""") }, cancellationToken);
        Assert.Equal(12, reservationAck.Sequence);

        var settled = reserved with
        {
            Progress = 72,
            ToolCalls = 6,
            PromptTokens = 10200,
            CompletionTokens = 350,
            RequestInFlight = false,
            ReservedTokens = 0
        };
        return (worker.Id, assignment, new() { Sequence = 13, Execution = settled, Memory = Memory(settled, 13, """["sixth response"]""") });
    }

    private static async Task AssertCheckpointAsync(AiMongoFixture fixture, string workerId, AiAssignment assignment,
        AiExecutionCheckpoint checkpoint, AiAnalysisJob committed, AiAnalysisJob current, CancellationToken cancellationToken)
    {
        Assert.Equal(checkpoint.Sequence, current.CheckpointSequence);
        Assert.False(string.IsNullOrWhiteSpace(current.CheckpointHash));
        Assert.Equal(committed.CheckpointHash, current.CheckpointHash);
        Assert.False(string.IsNullOrWhiteSpace(current.Context.ConversationPath));
        Assert.Equal(committed.Context.ConversationPath, current.Context.ConversationPath);
        var contextFile = Path.Combine(fixture.Workspace.Paths.DataDirectory, current.Context.ConversationPath!);
        Assert.Equal(contextFile, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(contextFile)!, "*.json")));
        Assert.Equal(checkpoint.Execution.Progress, current.Progress);
        Assert.Equal(checkpoint.Execution.ModelRequests, current.ModelRequests);
        Assert.Equal(checkpoint.Execution.ToolCalls, current.ToolCalls);
        Assert.Equal(checkpoint.Execution.PromptTokens, current.PromptTokens);
        Assert.Equal(checkpoint.Execution.CompletionTokens, current.CompletionTokens);
        Assert.Equal(checkpoint.Execution.EstimatedTokens, current.EstimatedTokens);
        Assert.Equal(checkpoint.Execution.RequestInFlight, current.RequestInFlight);
        Assert.Equal(checkpoint.Execution.ReservedTokens, current.ReservedTokens);
        Assert.False(current.UnsettledModelRequest);
        Assert.Equal(0L, current.UnsettledReservedTokens);

        var specification = await fixture.Execution.GetExecutionAsync(workerId, assignment.JobId, assignment.Attempt, assignment.LeaseToken,
            cancellationToken);
        var expectedMemory = Assert.IsType<AiAnalysisMemory>(checkpoint.Memory);
        var memory = Assert.IsType<AiAnalysisMemory>(specification.Memory);
        Assert.Equal(checkpoint.Sequence, specification.CheckpointSequence);
        Assert.Equal(expectedMemory.Version, memory.Version);
        Assert.Equal(expectedMemory.ConversationJson, memory.ConversationJson);
    }

    private static Task<AiAnalysisJob> LoadAsync(AiMongoFixture fixture, AiAssignment assignment, CancellationToken cancellationToken) =>
        fixture.Jobs.Find(value => value.Id == assignment.JobId).SingleAsync(cancellationToken);

    private static Task<AiCheckpointAcknowledgement> SubmitAsync(AiJobExecutionService service, string workerId, AiAssignment assignment,
        AiExecutionCheckpoint checkpoint, CancellationToken cancellationToken) =>
        service.CheckpointAsync(workerId, assignment.JobId, assignment.Attempt, assignment.LeaseToken, checkpoint, cancellationToken);

    private static AiJobExecutionService AnotherService(AiMongoFixture fixture, IMongoContext context)
    {
        var paths = fixture.Workspace.Paths;
        var isolatedLocks = new AppPaths(paths.DataDirectory, Path.Combine(paths.RecordsDirectory, Guid.NewGuid().ToString("N")));
        return new(context, fixture.Settings, isolatedLocks, fixture.Workers, fixture.Library, fixture.Protector, fixture.Publisher,
            fixture.MarkerPublisher, new(paths, fixture.Workspace.Data), new());
    }

    private static WorkerJobProgress Progress(AiAssignment assignment) =>
        new() { JobId = assignment.JobId, Attempt = assignment.Attempt, LeaseToken = assignment.LeaseToken };

    private static AiAnalysisMemory Memory(AiExecutionState execution, long version, string conversation) =>
        new() { JobId = execution.JobId, SessionId = execution.SessionId, Version = version, ConversationJson = conversation };
}
