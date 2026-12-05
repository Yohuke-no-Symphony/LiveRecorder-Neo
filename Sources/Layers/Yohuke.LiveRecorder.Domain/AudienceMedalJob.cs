namespace Yohuke.LiveRecorder.Domain;

/// <summary>一次全站、录制场次或运营报告范围内的粉丝牌采集。</summary>
public sealed class AudienceMedalJob : Entity
{
    public const string COLLECTION = "audience_medal_jobs";

    public string Kind { get; set; } = "";
    public bool ArchiveDataPurged { get; set; }
    public string State { get; set; } = "Preparing";
    public string? WorkerId { get; set; }
    public bool WaitingForWorker { get; set; }
    public string? CollectionWaitReason { get; set; }
    public string? ExecutingWorkerId { get; set; }
    public string? AccountId { get; set; }
    public string? OwnerId { get; set; }
    public string? SessionId { get; set; }
    public string? AutomaticStreamerId { get; init; }
    public string? PreferredAccountId { get; set; }
    public string? SessionTitle { get; set; }
    public string? ReportId { get; set; }
    public DateTime? PreparationStartedAtUtc { get; set; }
    public DateTime? PreparedAtUtc { get; set; }
    public DateTime? CollectionStartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? LastProcessedItemId { get; set; }
    public int Total { get; set; }
    public int Processed { get; set; }
    public int Failed { get; set; }
    public Dictionary<string, int> FailureReasons { get; set; } = new();
    public int Hidden { get; set; }
    public int Succeeded { get; set; }
    public string? Error { get; set; }
}
