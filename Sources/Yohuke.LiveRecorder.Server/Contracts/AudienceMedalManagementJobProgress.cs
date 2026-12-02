using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>包含采集账号、任务归属及失败原因的管理员进度详情。</summary>
public sealed record AudienceMedalManagementJobProgress : OperationsMedalJobProgress
{
    internal AudienceMedalManagementJobProgress(AudienceMedalJob job) : base(job)
    {
        AccountId = job.AccountId;
        OwnerId = job.OwnerId;
        ReportId = job.ReportId;
        SessionId = job.SessionId;
        SessionTitle = job.SessionTitle;
        FailureReasons = job.FailureReasons;
    }

    public string? AccountId { get; }
    public string? OwnerId { get; }
    public string? ReportId { get; }
    public string? SessionId { get; }
    public string? SessionTitle { get; }
    public IReadOnlyDictionary<string, int> FailureReasons { get; }
}
