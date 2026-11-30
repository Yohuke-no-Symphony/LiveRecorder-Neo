using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Tasks;

/// <summary>复用有界日志批次保存明确归属的主站事件，并隔离日志写入故障。</summary>
public sealed class TaskEventLogStore(TranscodeWorkerLogStore logs, ILogger<TaskEventLogStore> logger)
{
    internal const string LOCAL_WORKER_ID = "local";

    /// <summary>保存一个场次事件；固定事件身份允许历史快照重复查询而不产生重复日志。</summary>
    public Task WriteRecordingAsync(string workerId, string sessionId, string stage, string level, string message,
        DateTime timestampUtc, string? eventId = null, string source = "ServerEvent", CancellationToken cancellationToken = default) =>
        WriteAsync(workerId, eventId ?? Guid.NewGuid().ToString("N"), new()
        {
            JobId = sessionId, Stage = stage, Level = level, Message = message, TimestampUtc = timestampUtc, Source = source
        }, cancellationToken);

    /// <summary>在运营 AI 根任务的分析阶段记录一个可幂等重放的主站警告。</summary>
    public Task WriteAudienceAnalysisAsync(string taskId, string eventId, string message, DateTime timestampUtc,
        CancellationToken cancellationToken) =>
        WriteAsync(LOCAL_WORKER_ID, "audience-analysis:" + taskId + ":" + eventId, new()
        {
            JobId = taskId, Stage = OperationsAudiencePreferencesStages.ANALYZING, Level = "Warning",
            Message = message, TimestampUtc = timestampUtc, Source = "ServerEvent"
        }, cancellationToken, isolateUnexpectedFailures: true);

    private async Task WriteAsync(string workerId, string identity, WorkerLogEntry entry, CancellationToken cancellationToken,
        bool isolateUnexpectedFailures = false)
    {
        var timestamp = new DateTime(entry.TimestampUtc.Ticks / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
        var batch = new WorkerLogBatch
        {
            StreamId = TranscodeAssetRegistry.Hash(workerId + ":task-event:" + identity)[..32],
            BatchId = TranscodeAssetRegistry.Hash(workerId + ":task-event-batch:" + identity)[..32],
            Entries = [entry with
            {
                Sequence = 1,
                TimestampUtc = timestamp,
                Message = entry.Message.Length > TranscodeWorkerLogStore.MAX_MESSAGE_LENGTH
                    ? entry.Message[..TranscodeWorkerLogStore.MAX_MESSAGE_LENGTH] : entry.Message
            }]
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await logs.AppendAsync(workerId, batch, timeout.Token,
                entry.Source == "SessionSnapshot" ? timestamp : null);
        }
        catch (OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Task log persistence timed out for {TaskId} at {Stage}", entry.JobId, entry.Stage);
            }
        }
        catch (Exception error) when (isolateUnexpectedFailures || error is MongoException or InfrastructureException or TimeoutException)
        {
            logger.LogWarning(error, "Task log persistence failed for {TaskId} at {Stage}", entry.JobId, entry.Stage);
        }
    }
}
