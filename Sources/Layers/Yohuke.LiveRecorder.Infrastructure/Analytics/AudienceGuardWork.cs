namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class AudienceGuardWork
{
    public string Id { get; set; } = "";
    public int NextPage { get; set; } = 1;
    public int? TotalPages { get; set; }
    public int Attempts { get; set; }
    public DateTime NextAttemptAtUtc { get; set; }
    public string? WorkerId { get; set; }
    public string? CredentialHash { get; set; }
    public string? LeaseTokenHash { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public string? CompletedTokenHash { get; set; }
    public string? CompletedWorkerId { get; set; }
    public string? CompletedCredentialHash { get; set; }
}
