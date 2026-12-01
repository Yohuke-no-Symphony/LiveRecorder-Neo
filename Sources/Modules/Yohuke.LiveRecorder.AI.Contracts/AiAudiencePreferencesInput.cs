using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>固定到一份运营报表的群体或单用户证据。</summary>
public sealed record AiAudiencePreferencesInput
{
    public const int SECTION_EXECUTION_VERSION = 3;
    public const int ARCHIVE_EXECUTION_VERSION = 4;
    public const int INSPECTION_EXECUTION_VERSION = 5;

    public string Scope { get; init; } = "Group";
    public string Language { get; init; } = "zh-CN";
    public IReadOnlyList<AiAudienceEvidence> Evidence { get; init; } = [];

    /// <summary>新任务使用弹幕原文及对应的提示词，历史任务沿用其原有请求指纹。</summary>
    public bool UsesOriginalDanmu { get; init; }

    /// <summary>指定新版执行分片的类别，空值对应历史整份报表协议。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Section { get; init; }

    /// <summary>支持独立归档读取的场次目录。旧任务保留原有分页和请求内容。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<AiAudienceArchiveSource>? ArchiveSources { get; init; }

    /// <summary>启用使用场次统计并按需读取原文的新协议。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool InspectionEnabled { get; init; }
}
