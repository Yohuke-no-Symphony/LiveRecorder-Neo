using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Transport;

internal interface IAiExecutionTransport
{
    Task<AiExecutionSpecification> GetExecutionAsync(AiAssignment assignment, CancellationToken cancellationToken);
    Task<AiAudienceArchivePage> ReadAudienceArchiveAsync(AiAssignment assignment, AiAudienceArchiveQuery query, CancellationToken cancellationToken);
    Task<AiSessionInspectionPage> ReadSessionInspectionAsync(AiAssignment assignment, AiSessionInspectionQuery query, CancellationToken cancellationToken);
    Task DownloadAsync(AiAssignment assignment, AiInputSource source, string destination, long bytesPerSecond, CancellationToken cancellationToken);
    Task<AiCheckpointAcknowledgement> CheckpointAsync(AiAssignment assignment, AiExecutionCheckpoint payload, CancellationToken cancellationToken);
    Task<AiCheckpointAcknowledgement> CompleteAsync(AiAssignment assignment, AiExecutionResult payload, CancellationToken cancellationToken);
}
