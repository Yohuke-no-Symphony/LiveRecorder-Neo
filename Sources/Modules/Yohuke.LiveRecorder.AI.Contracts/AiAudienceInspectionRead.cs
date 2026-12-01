namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>场次查询页的送达凭据及恢复位置。</summary>
public sealed record AiAudienceInspectionRead(AiSessionInspectionQuery Query, int? NextCursor, string? Revision)
{
    public AiAudienceEvidence? Evidence { get; init; }
    public string? Error { get; init; }
}
