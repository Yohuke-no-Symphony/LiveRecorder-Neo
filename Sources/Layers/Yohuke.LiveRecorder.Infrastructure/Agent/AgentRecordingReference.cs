namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed record AgentRecordingReference(
    string Id, string Title, string RoomId, string StreamerId, string? StreamerName,
    DateTime StartedAtUtc, DateTime? EndedAtUtc, int MediaRevision);
