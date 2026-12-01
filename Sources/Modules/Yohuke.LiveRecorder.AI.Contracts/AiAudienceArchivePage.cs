using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>归档工具已交付的证据页以及与查询范围绑定的续读游标。</summary>
public sealed record AiAudienceArchivePage
{
    public IReadOnlyList<AiAudienceEvidence> Items { get; init; } = [];
    public int? NextCursor { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revision { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }
}
