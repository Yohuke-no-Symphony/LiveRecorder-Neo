using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.AI;

internal sealed record AiAudienceToolReceipt
{
    public string Id { get; init; } = "";
    public string JobId { get; init; } = "";
    public string WindowKey { get; init; } = "";
    public string Revision { get; init; } = "";
    public int? NextCursor { get; init; }
    public string[] EvidenceIds { get; init; } = [];
    public bool RequiresSessionAnalytics { get; init; }
    public AiAudienceArchivePage? Archive { get; init; }
    public AiSessionInspectionPage? Inspection { get; init; }
    public AiAudienceEvidence? Statistics { get; init; }

    internal IEnumerable<AiAudienceEvidence> Evidence() =>
        Archive?.Items ?? (Inspection?.Evidence is { } evidence ? [evidence] : Statistics is { } statistics ? [statistics] : []);
}
