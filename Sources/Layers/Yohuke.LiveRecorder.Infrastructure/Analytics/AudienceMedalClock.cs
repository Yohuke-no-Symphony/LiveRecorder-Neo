namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class AudienceMedalClock
{
    public string Id { get; set; } = "global";
    public string? JobId { get; set; }
    public string? Uid { get; set; }
    public string? WorkerId { get; set; }
    public string? WorkerCredentialHash { get; set; }
    public string? LeaseTokenHash { get; set; }
    public string? AccountVersion { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public DateTime? GuardLeaseUntilUtc { get; set; }
    public string? GuardLeaseTokenHash { get; set; }
    public string? CompletedTokenHash { get; set; }
    public string? CompletedWorkerHash { get; set; }
    public string? CompletedJobId { get; set; }
    public string? CompletedWorkerId { get; set; }
    public DateTime? CooldownUntilUtc { get; set; }
    public DateTime? RateLimitedUntilUtc { get; set; }
    public int RateLimitedAttempts { get; set; }
    public DateTime? LastRequestAtUtc { get; set; }
    public DateTime? LastScanUtc { get; set; }
    public List<PlatformRequestLease> ParallelLeases { get; set; } = [];
    public Dictionary<string, DateTime> AccountLastUsedAtUtc { get; set; } = new(StringComparer.Ordinal);
    public DateTime? ExclusiveWaitingUntilUtc { get; set; }
    public PlatformRequestDeferral? PendingDeferral { get; set; }
}
