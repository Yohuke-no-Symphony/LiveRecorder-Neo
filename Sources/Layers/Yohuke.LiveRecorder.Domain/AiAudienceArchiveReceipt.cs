using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>记录已对当前分片确认的查询和证据，用于幂等续读与引用复核。</summary>
public sealed record AiAudienceArchiveReceipt(string Key, string WindowKey, AiAudienceArchivePage Page);
