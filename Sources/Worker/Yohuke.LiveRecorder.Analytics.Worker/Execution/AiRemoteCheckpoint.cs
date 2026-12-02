using Yohuke.LiveRecorder.AI;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Storage;
using Yohuke.LiveRecorder.Analytics.Worker.Transport;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class AiRemoteCheckpoint(AiCheckpointStore store, AiExecutionLease lease, IAiExecutionTransport transport) : IAiRunCheckpoint
{
    private readonly SemaphoreSlim writes = new(1, 1);
    private int? replayRequest;
    private bool replayProcessing;

    internal bool RequiresConfirmedSettlement { get; set; }

    internal AiAnalysisJob PrepareRecovery(AiExecutionSpecification specification)
    {
        var local = store.Read();
        var recovery = store.RecoveryCheckpoint();
        var requestJournal = local.Journal?.RequestNumber == recovery.ModelRequests ? local.Journal : null;
        if (requestJournal is { Applied: false, HasKnownResponse: true } journal)
        {
            replayRequest = journal.RequestNumber;
            replayProcessing = true;
            var execution = AiCheckpointStore.Clone(journal.BeforeExecution);
            execution.ModelRequests = Math.Max(0, execution.ModelRequests - 1);
            execution.RequestInFlight = false;
            execution.ReservedTokens = 0;
            store.Update(value =>
            {
                value.Memory = AiCheckpointStore.Clone(journal.BeforeMemory);
                value.Execution = execution;
                value.Journal!.Returned = false;
            });
            return AiExecutionMapper.ToJob(execution);
        }
        if (requestJournal is { Dispatched: true, HasKnownResponse: false })
        {
            throw new AiExecutionPausedException("The result of the dispatched AI request is unknown.");
        }
        if (!recovery.HasDispatchedRequest && (requestJournal is not null || local.Execution.RequestInFlight || local.Pending?.Execution.RequestInFlight == true))
        {
            store.Update(value =>
            {
                value.Execution = AiCheckpointStore.Clone(specification.Execution);
                if (value.InputReady)
                {
                    value.Execution.Snapshot = AiCheckpointStore.Clone(local.Execution.Snapshot);
                }
                value.Memory = AiCheckpointStore.Clone(specification.Memory ?? value.Memory);
                value.Sequence = specification.CheckpointSequence;
                value.Pending = null;
                value.Journal = null;
            });
        }
        return AiExecutionMapper.ToJob(store.Read().Execution);
    }

    internal async Task FlushRecoveredSettlementAsync(CancellationToken cancellationToken)
    {
        if (!RequiresConfirmedSettlement || !lease.ReportOnly)
        {
            return;
        }

        var current = store.Read();
        if (current.Execution.RequestInFlight || current.Journal is not { Applied: true, HasKnownResponse: true })
        {
            return;
        }

        await FlushSettlementAsync(current, cancellationToken);
    }

    /// <inheritdoc />
    public Task SaveAsync(AiAnalysisJob job, CancellationToken cancellationToken) => SaveCoreAsync(job, null, cancellationToken);

    /// <inheritdoc />
    public Task SaveMemoryAsync(AiAnalysisJob job, AiAnalysisMemory memory, CancellationToken cancellationToken) => SaveCoreAsync(job, memory, cancellationToken);

    /// <inheritdoc />
    public Task<AiAnalysisMemory> LoadMemoryAsync(AiAnalysisJob job, CancellationToken cancellationToken) => Task.FromResult(store.Read().Memory);

    private async Task SaveCoreAsync(AiAnalysisJob job, AiAnalysisMemory? memory, CancellationToken cancellationToken)
    {
        await writes.WaitAsync(cancellationToken);
        try
        {
            var replay = job.RequestInFlight && replayRequest == job.ModelRequests;
            if (job.RequestInFlight && !replay)
            {
                lease.RequireModelCall();
                var current = store.Read();
                if (current.Journal is { Dispatched: true } previous)
                {
                    if (!previous.HasKnownResponse || !previous.Applied)
                    {
                        throw new AiExecutionPausedException("An earlier AI request has an unknown result.");
                    }
                    if (RequiresConfirmedSettlement && !previous.SettlementConfirmed)
                    {
                        await FlushSettlementAsync(current, cancellationToken);
                        lease.RequireModelCall();
                    }
                }
            }
            store.Update(value =>
            {
                var beforeReservation = value.Execution;
                value.Execution = LocalExecution(job);
                if (memory is not null)
                {
                    value.Memory = AiCheckpointStore.Clone(memory);
                    if (!job.RequestInFlight && value.Journal is { Returned: true })
                    {
                        value.Journal.Applied = true;
                    }
                }
                if (job.RequestInFlight && !replay)
                {
                    value.Journal = new()
                    {
                        RequestNumber = job.ModelRequests, BeforeExecution = LocalExecution(job),
                        BeforeMemory = AiCheckpointStore.Clone(value.Memory),
                        BeforeReservation = RequiresConfirmedSettlement ? beforeReservation : null
                    };
                }
            });
            if (replay)
            {
                replayRequest = null;
                return;
            }
            if (replayProcessing)
            {
                if (memory is null || store.Read().Journal is not { Returned: true, Applied: true })
                {
                    return;
                }
                replayProcessing = false;
            }
            if (store.Read().Journal is { Dispatched: true, HasKnownResponse: false })
            {
                return;
            }
            if (!lease.CanReport)
            {
                return;
            }
            try
            {
                await FlushCurrentAsync(cancellationToken);
                if (job.RequestInFlight)
                {
                    store.Update(value => value.Journal!.Confirmed = true);
                }
            }
            catch (Exception error) when (IsTransient(error, cancellationToken))
            {
                lease.Disconnect();
                if (job.RequestInFlight)
                {
                    throw new AiExecutionPausedException();
                }
            }
        }
        finally
        {
            writes.Release();
        }
    }

    private async Task FlushSettlementAsync(AiWorkerCheckpoint current, CancellationToken cancellationToken)
    {
        if (current.Pending is not null)
        {
            await SendPendingAsync(current, cancellationToken);
        }
        if (store.Read().Journal is not { SettlementConfirmed: true } || lease.ReportOnly)
        {
            await FlushCurrentAsync(cancellationToken);
        }
    }

    internal async Task FlushCurrentAsync(CancellationToken cancellationToken)
    {
        if (!lease.CanReport)
        {
            throw new AiExecutionPausedException();
        }
        var current = store.Read();
        if (current.Pending is not null)
        {
            await SendPendingAsync(current, cancellationToken);
        }
        current = store.Read();
        store.Update(value => value.Pending = new()
        {
            Sequence = value.Sequence + 1, Execution = WireExecution(value.Execution), Memory = AiCheckpointStore.Clone(value.Memory)
        });
        await SendPendingAsync(store.Read(), cancellationToken);
    }

    private async Task SendPendingAsync(AiWorkerCheckpoint current, CancellationToken cancellationToken)
    {
        var payload = current.Pending!;
        var ack = await transport.CheckpointAsync(current.Assignment, payload, cancellationToken);
        if (RequiresConfirmedSettlement && payload.Execution.RequestInFlight &&
            current.Journal is { Dispatched: false, Confirmed: false, BeforeReservation: not null } reservation &&
            reservation.RequestNumber == payload.Execution.ModelRequests)
        {
            while (ack.State == AiCheckpointAcknowledgement.CALL_CAPACITY_BUSY && ack.Sequence == current.Sequence)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
                lease.RequireModelCall();
                ack = await transport.CheckpointAsync(current.Assignment, payload, cancellationToken);
            }
            if (ack.State == AiCheckpointAcknowledgement.CALL_LIMIT_REACHED && ack.Sequence == current.Sequence)
            {
                store.Update(value =>
                {
                    value.Execution = reservation.BeforeReservation;
                    value.Memory = reservation.BeforeMemory;
                    value.Pending = null;
                    value.Journal = null;
                });
                throw new AiProviderException("AI_CALL_LIMIT_REACHED");
            }
        }
        if (ack.Sequence != payload.Sequence ||
            ack.State is AiCheckpointAcknowledgement.CALL_CAPACITY_BUSY or AiCheckpointAcknowledgement.CALL_LIMIT_REACHED)
        {
            throw new InvalidDataException("The coordinator acknowledged a different AI checkpoint sequence.");
        }
        var confirmsSettlement = RequiresConfirmedSettlement && !payload.Execution.RequestInFlight && payload.Memory is not null &&
            current.Journal is { Applied: true, HasKnownResponse: true } settlement &&
            settlement.RequestNumber == payload.Execution.ModelRequests;
        store.Update(value =>
        {
            value.Sequence = ack.Sequence;
            value.Pending = null;
            if (confirmsSettlement)
            {
                value.Journal!.SettlementConfirmed = true;
            }
        });
        if (confirmsSettlement && lease.ReportOnly && ack.State == "Running")
        {
            lease.ConfirmSettlement();
        }
    }

    internal async Task CompleteAsync(AiAnalysisJob job, AiConnectionTestOutcome? connectionTest, CancellationToken cancellationToken)
    {
        await writes.WaitAsync(cancellationToken);
        try
        {
            store.Update(value => value.Execution = LocalExecution(job));
            var current = store.Read();
            if (current.PendingResult is null)
            {
                store.Update(value =>
                {
                    value.State = "Reporting";
                    value.PendingResult = new()
                    {
                        Sequence = Math.Max(value.Sequence, value.Pending?.Sequence ?? 0) + 1, Execution = WireExecution(value.Execution),
                        Memory = AiCheckpointStore.Clone(value.Memory), ConnectionTest = connectionTest,
                        Stages = value.Stages.Select(stage => stage with
                        {
                            State = stage.State == "Pending" ? "Skipped" : stage.State == "Running" ? "Completed" : stage.State,
                            Progress = stage.State == "Running" ? 100 : stage.Progress,
                            FinishedAtUtc = stage.FinishedAtUtc ?? DateTime.UtcNow
                        }).ToList()
                    };
                });
            }
            if (!lease.CanReport)
            {
                throw new AiExecutionPausedException();
            }
            current = store.Read();
            if (current.Pending is not null)
            {
                await SendPendingAsync(current, cancellationToken);
                current = store.Read();
            }
            var ack = await transport.CompleteAsync(current.Assignment, current.PendingResult!, cancellationToken);
            if (ack.Sequence != current.PendingResult!.Sequence)
            {
                throw new InvalidDataException("The coordinator acknowledged a different AI result sequence.");
            }
            store.Update(value =>
            {
                value.Sequence = ack.Sequence;
                value.PendingResult = null;
                value.State = "Completed";
            });
        }
        finally
        {
            writes.Release();
        }
    }

    private static bool IsTransient(Exception error, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested && error is not WorkerLeaseLostException &&
        error is HttpRequestException or IOException or OperationCanceledException;

    private static AiExecutionState LocalExecution(AiAnalysisJob job)
    {
        var execution = AiExecutionMapper.ToExecution(job);
        execution.Snapshot.EvidenceRelativePath = job.Snapshot.EvidenceRelativePath;
        return execution;
    }

    private static AiExecutionState WireExecution(AiExecutionState execution) => AiExecutionMapper.ToExecution(AiExecutionMapper.ToJob(execution));
}
