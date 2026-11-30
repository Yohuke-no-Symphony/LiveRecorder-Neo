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
}
