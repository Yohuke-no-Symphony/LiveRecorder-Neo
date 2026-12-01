namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>记录分片已读取的归档范围、页和后续游标，供对话恢复。</summary>
public sealed record AiAudienceArchiveRead(AiAudienceArchiveQuery Query, AiAudienceArchivePage Page);
