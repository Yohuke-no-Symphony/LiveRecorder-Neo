namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class AudienceMedalWorkItem
{
    public string Id { get; set; } = "";
    public string JobId { get; set; } = "";
    public string Uid { get; set; } = "";
    public string State { get; set; } = "Pending";
    public string? CompletedTokenHash { get; set; }
    public string? CompletedWorkerId { get; set; }
    public string? CompletedCredentialHash { get; set; }
}
