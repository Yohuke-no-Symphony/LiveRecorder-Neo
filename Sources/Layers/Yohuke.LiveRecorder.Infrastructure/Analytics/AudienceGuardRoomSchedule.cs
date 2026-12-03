namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class AudienceGuardRoomSchedule
{
    public string Id { get; set; } = "";
    public DateTime? LastSuccessAtUtc { get; set; }
    public DateTime? LastAttemptAtUtc { get; set; }
    public DateTime? LastCronOccurrenceAtUtc { get; set; }
    public bool WasRecording { get; set; }
    public bool PendingRecordingStart { get; set; }
    public string? RecordingSessionId { get; set; }
}
