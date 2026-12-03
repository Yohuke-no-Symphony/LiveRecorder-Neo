using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>场次索引或指定账号的跨场次报表及其发布记录。</summary>
public sealed class OperationsAnalyticsJob : Entity
{
    public const string COLLECTION = "operationsAnalyticsJobs";

    public string Kind { get; set; } = OperationsAnalyticsAssignment.INDEX_SESSION;
    public string SessionId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string State { get; set; } = "Queued";
    public string Stage { get; set; } = "WaitingForWorker";
    public List<WorkerStageSnapshot> Stages { get; set; } = [];
    public int Attempt { get; set; }
    public string? WorkerId { get; set; }
    public string? WorkerCredentialHash { get; set; }
    public string? LeaseTokenHash { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public DateTime? RetryAtUtc { get; set; }
    public DateTime? LastProgressAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public double Progress { get; set; }
    public string? ErrorCode { get; set; }
    public long IndexLength { get; set; }
    public string? IndexSha256 { get; set; }
    public int Priority { get; set; }
    public string? OwnerId { get; set; }
    public string? OwnerName { get; set; }
    public OperationsAnalyticsQuery? ReportQuery { get; set; }
    public string? ReportUserName { get; set; }
    public OperationsAnalyticsRoom[] ReportRooms { get; set; } = [];
    public OperationsMedalReportContext? MedalContext { get; set; }
    public OperationsGuardSnapshotReference[] GuardSnapshots { get; set; } = [];
    public string? ReportTimeZone { get; set; }
    public DateTime? ReportFromUtc { get; set; }
    public DateTime? ReportToUtc { get; set; }
    public string? ReportScopeFingerprint { get; set; }
    public OperationsAnalyticsCoverage ReportCoverage { get; set; } = new();
}
