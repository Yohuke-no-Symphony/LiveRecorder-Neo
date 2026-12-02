using Yohuke.LiveRecorder.AI;
using System.Text.Json;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Execution;
using Yohuke.LiveRecorder.Analytics.Worker.Storage;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Analytics.Worker.Tests;

public sealed class AiAudienceSectionCheckpointTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ai-section-checkpoint-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task TruncatedResponseReplaysWithItsUsageBeforeReleasingReportOnlyLease()
    {
        var store = new AiCheckpointStore(directory, new() { JobId = "section", Attempt = 1 });
        var lease = new AiExecutionLease();
        lease.Renew(90);
        var checkpoint = new AiRemoteCheckpoint(store, lease, new AiTestTransport()) { RequiresConfirmedSettlement = true };
        var provider = new AiTestChatClient
        {
            Handler = () => throw new AiProviderException("AI_OUTPUT_LIMIT_REACHED", true, 75, 2048)
        };
        var job = new AiAnalysisJob { Id = "section", State = "Running", ModelRequests = 1, RequestInFlight = true };
        await checkpoint.SaveAsync(job, default);

        await Assert.ThrowsAsync<AiProviderException>(() => new JournaledAiChatClient(provider, store, lease, audienceSection: true)
            .CompleteAsync(job.Settings, "key", new(), new(), 2048, default));
        var persisted = new AiCheckpointStore(directory, store.Read().Assignment);
        Assert.True(persisted.RecoveryCheckpoint().HasKnownResponse);
        Assert.False(persisted.Read().Journal!.Applied);

        var reportingLease = new AiExecutionLease();
        reportingLease.Renew(90, true);
        var transport = new AiTestTransport();
        var recovery = new AiRemoteCheckpoint(persisted, reportingLease, transport) { RequiresConfirmedSettlement = true };
        var recovered = recovery.PrepareRecovery(new() { Execution = AiExecutionMapper.ToExecution(job) });
        Assert.Equal(0, recovered.ModelRequests);
        recovered.ModelRequests++;
        recovered.RequestInFlight = true;
        await recovery.SaveAsync(recovered, default);

        var journaled = new JournaledAiChatClient(provider, persisted, reportingLease, audienceSection: true);
        var replay = await Assert.ThrowsAsync<AiProviderException>(() => journaled.CompleteAsync(job.Settings, "key", new(), new(), 2048, default));
        Assert.Equal("AI_OUTPUT_LIMIT_REACHED", replay.Code);
        Assert.Equal(75, replay.PromptTokens);
        Assert.Equal(2048, replay.CompletionTokens);
        Assert.True(replay.UnknownOutcome);
        Assert.True(reportingLease.ReportOnly);
        Assert.Equal(1, provider.Calls);

        recovered.RequestInFlight = false;
        recovered.PromptTokens = replay.PromptTokens!.Value;
        recovered.CompletionTokens = replay.CompletionTokens!.Value;
        await recovery.SaveMemoryAsync(recovered, new() { JobId = recovered.Id }, default);

        Assert.False(reportingLease.ReportOnly);
        Assert.Equal(2048, Assert.Single(transport.Checkpoints).Execution.CompletionTokens);
        provider.Handler = null;
        recovered.ModelRequests++;
        recovered.RequestInFlight = true;
        await recovery.SaveAsync(recovered, default);
        await journaled.CompleteAsync(job.Settings, "key", new(), new(), 2048, default);
        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public async Task RecoveryResendsPreviouslyAppliedSettlementWhenAcknowledgementWasLost()
    {
        var store = new AiCheckpointStore(directory, new() { JobId = "section", Attempt = 1 });
        var lease = new AiExecutionLease();
        lease.Renew(90);
        var transfer = new AiTestTransport();
        var checkpoint = new AiRemoteCheckpoint(store, lease, transfer) { RequiresConfirmedSettlement = true };
        var provider = new AiTestChatClient();
        var job = new AiAnalysisJob { Id = "section", State = "Running", ModelRequests = 1, RequestInFlight = true };
        await checkpoint.SaveAsync(job, default);
        await new JournaledAiChatClient(provider, store, lease).CompleteAsync(job.Settings, "key", new(), new(), 2048, default);

        job.RequestInFlight = false;
        job.CompletionTokens = 2;
        transfer.FailCheckpointCount = 1;
        await checkpoint.SaveMemoryAsync(job, new() { JobId = job.Id, Version = 3 }, default);
        Assert.False(lease.CanReport);
        Assert.True(store.Read().Journal!.Applied);

        var reportingLease = new AiExecutionLease();
        reportingLease.Renew(90, true);
        var transport = new AiTestTransport();
        var recovery = new AiRemoteCheckpoint(store, reportingLease, transport) { RequiresConfirmedSettlement = true };
        var recovered = recovery.PrepareRecovery(new() { Execution = AiExecutionMapper.ToExecution(job) });
        await recovery.FlushRecoveredSettlementAsync(default);

        Assert.Equal(1, recovered.ModelRequests);
        Assert.Equal(2, recovered.CompletionTokens);
        Assert.False(reportingLease.ReportOnly);
        Assert.Equal(JsonSerializer.Serialize(transfer.Checkpoints[^1]), JsonSerializer.Serialize(Assert.Single(transport.Checkpoints)));
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task ReconnectedHeartbeatCannotDiscardUnacknowledgedResponseForAnotherRound()
    {
        var store = new AiCheckpointStore(directory, new() { JobId = "section", Attempt = 1 });
        var lease = new AiExecutionLease();
        lease.Renew(90);
        var transfer = new AiTestTransport();
        var checkpoint = new AiRemoteCheckpoint(store, lease, transfer) { RequiresConfirmedSettlement = true };
        var provider = new AiTestChatClient();
        var job = new AiAnalysisJob { Id = "section", State = "Running", ModelRequests = 1, RequestInFlight = true };
        await checkpoint.SaveAsync(job, default);
        await new JournaledAiChatClient(provider, store, lease).CompleteAsync(job.Settings, "key", new(), new(), 2048, default);

        job.RequestInFlight = false;
        job.CompletionTokens = 2;
        transfer.FailCheckpointCount = 2;
        await checkpoint.SaveMemoryAsync(job, new() { JobId = job.Id }, default);
        lease.Renew(90);
        job.RequestInFlight = true;
        job.ModelRequests++;

        await Assert.ThrowsAsync<IOException>(() => checkpoint.SaveAsync(job, default));

        var proof = store.RecoveryCheckpoint();
        Assert.Equal(1, proof.ModelRequests);
        Assert.True(proof.HasKnownResponse);
        Assert.False(store.Read().Journal!.SettlementConfirmed);
        Assert.Equal(JsonSerializer.Serialize(transfer.Checkpoints[1]), JsonSerializer.Serialize(transfer.Checkpoints[2]));
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task ExhaustedReportBudgetRollsBackUnsentReservationAndReusesSequence()
    {
        var store = new AiCheckpointStore(directory, new() { JobId = "section", Attempt = 1 });
        var job = new AiAnalysisJob { Id = "section", State = "Running", ModelRequests = 1 };
        await SaveInitialStateAsync(store, job);
        var lease = new AiExecutionLease();
        lease.Renew(90);
        var transport = new AiTestTransport
        {
            AcknowledgeCheckpoint = payload => payload.Execution.RequestInFlight
                ? new() { Sequence = payload.Sequence - 1, State = AiCheckpointAcknowledgement.CALL_LIMIT_REACHED }
                : new() { Sequence = payload.Sequence, State = payload.Execution.State }
        };
        var checkpoint = new AiRemoteCheckpoint(store, lease, transport) { RequiresConfirmedSettlement = true };
        job.ModelRequests++;
        job.RequestRetries++;
        job.ReservedTokens = 3000;
        job.RequestInFlight = true;

        var error = await Assert.ThrowsAsync<AiProviderException>(() => checkpoint.SaveAsync(job, default));
        Assert.Equal("AI_CALL_LIMIT_REACHED", error.Code);
        var durable = store.Read();
        Assert.Equal(1, durable.Sequence);
        Assert.Null(durable.Pending);
        Assert.Null(durable.Journal);
        Assert.Equal(1, durable.Execution.ModelRequests);
        Assert.Equal(0, durable.Execution.RequestRetries);
        Assert.Equal(0, durable.Execution.ReservedTokens);
        Assert.False(durable.Execution.RequestInFlight);

        var failed = AiExecutionMapper.ToJob(durable.Execution);
        failed.State = "Failed";
        failed.ErrorCode = error.Code;
        await checkpoint.SaveMemoryAsync(failed, durable.Memory, default);
        Assert.Equal(new long[] { 2, 2 }, transport.Checkpoints.Select(item => item.Sequence));
        Assert.Equal("Failed", store.Read().Execution.State);
        Assert.True(lease.CanReport);
    }

    [Fact]
    public async Task BusyReportBudgetResendsIdenticalPreflightBeforeProviderCanRun()
    {
        var store = new AiCheckpointStore(directory, new() { JobId = "section", Attempt = 1 });
        var lease = new AiExecutionLease();
        lease.Renew(90);
        var attempts = 0;
        var transfer = new AiTestTransport
        {
            AcknowledgeCheckpoint = payload => ++attempts == 1
                ? new() { Sequence = payload.Sequence - 1, State = AiCheckpointAcknowledgement.CALL_CAPACITY_BUSY }
                : new() { Sequence = payload.Sequence, State = payload.Execution.State }
        };
        var checkpoint = new AiRemoteCheckpoint(store, lease, transfer) { RequiresConfirmedSettlement = true };
        var job = new AiAnalysisJob { Id = "section", State = "Running", ModelRequests = 1, RequestInFlight = true };

        await checkpoint.SaveAsync(job, default);

        Assert.Equal(2, attempts);
        Assert.Equal(JsonSerializer.Serialize(transfer.Checkpoints[0]), JsonSerializer.Serialize(transfer.Checkpoints[1]));
        Assert.True(store.Read().Journal!.Confirmed);
        Assert.False(store.Read().Journal!.Dispatched);
    }

    private static Task SaveInitialStateAsync(AiCheckpointStore store, AiAnalysisJob job)
    {
        var lease = new AiExecutionLease();
        lease.Renew(90);
        return new AiRemoteCheckpoint(store, lease, new AiTestTransport()).SaveAsync(job, default);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }
}
