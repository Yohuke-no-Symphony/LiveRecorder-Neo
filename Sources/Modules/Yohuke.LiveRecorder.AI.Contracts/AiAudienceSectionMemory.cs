using System.Text.Json.Serialization;
using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>运营分片已读取的证据、已校验发现和下一轮调用需要的恢复状态。</summary>
public sealed class AiAudienceSectionMemory
{
    public int EvidenceReadCount { get; set; }
    public int? EvidenceCountBeforePendingPage { get; set; }
    public List<AiAudiencePreferenceFinding> Findings { get; set; } = [];
    public int EvidencePageSize { get; set; } = 4;
    public int SubmissionLength { get; set; } = 280;
    public int RetryCount { get; set; }
    public DateTimeOffset? RetryAfterUtc { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AiAudienceEvidence>? ArchiveEvidence { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AiAudienceArchiveRead>? ArchiveReads { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AiAudienceArchiveRead? PendingArchiveRead { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AiAudienceArchiveQuery? ArchiveRetryQuery { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AiAudienceInspectionRead>? InspectionReads { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AiAudienceInspectionRead? PendingInspectionRead { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AiSessionInspectionQuery? InspectionRetryQuery { get; set; }
}
