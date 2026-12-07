namespace Yohuke.LiveRecorder.Domain;

/// <summary>一次平台采集批次及可恢复的请求进度。</summary>
public sealed class PlatformCollectionJob : Entity
{
    public const string COLLECTION = "platform_collection_jobs";

    public string StreamerId { get; set; } = "";
    public TaskProvenance? Provenance { get; init; }
    public string StreamerUid { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool ArchiveDataPurged { get; set; }
    public string State { get; set; } = "Queued";
    public bool IsActive { get; set; } = true;
    public string? Bvid { get; set; }
    public string? Aid { get; init; }
    public string? VideoTitle { get; init; }
    public string? RootRpid { get; init; }
    public bool CollectVideoComments { get; set; }
    public string[]? RotatingRootRpids { get; set; }
    public string? CommentCursor { get; set; }
    public DateTime? CommentCutoffUtc { get; init; }
    public DateTime? FirstCommentPageReceivedAtUtc { get; set; }
    public DateTime? NewestCommentUtc { get; set; }
    public long? ExpectedReplyCount { get; init; }
    public int CompletedPages { get; set; }
    public int IncompleteReplyPages { get; set; }
    public string? DirectoryJobId { get; set; }
    public string? PaginationAccountId { get; set; }
    public DateTime DueAtUtc { get; set; }
    public DateTime? ObservedAtUtc { get; set; }
    public DateTime? CollectionStartedAtUtc { get; set; }
    public DateTime? PublishingStartedAtUtc { get; set; }
    public DateTime? PublishedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public string? Error { get; set; }
    public int Page { get; set; } = 1;
    public int Attempts { get; set; }
    public long? TotalCount { get; set; }
    public int ItemCount { get; set; }
    public DateTime? VideoFromUtc { get; set; }
    public DateTime? LastVideoPublishedAtUtc { get; set; }
    public bool DirectoryComplete { get; set; }
    public DateTime? StatisticsScheduledAtUtc { get; set; }
    public bool AutomaticStatisticsSkipped { get; set; }
    public string? StatisticsBatchId { get; set; }
    public DateTime? StatisticsBatchStartedAtUtc { get; set; }
    public string? LastStatisticsBatchId { get; set; }
    public DateTime? StatisticsDispatchCancelledAtUtc { get; set; }
    public string? WorkerId { get; set; }
    public string? WorkerCredentialHash { get; set; }
    public string? AccountId { get; set; }
    public string? AccountVersion { get; set; }
    public DateTime? RequestStartedAtUtc { get; set; }
    public string? LeaseTokenHash { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public string? CompletedTokenHash { get; set; }
}
