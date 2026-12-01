namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>在一个报表场次内读取指定类别和时间窗的原始记录。</summary>
public sealed record AiAudienceArchiveQuery
{
    public const int MAXIMUM_WINDOW_MS = 30 * 60 * 1000;
    public const int LEGACY_MAXIMUM_PAGE_SIZE = 8;
    public const int MAXIMUM_PAGE_SIZE = 40;
    public const int MAXIMUM_SEARCH_LENGTH = 80;

    public string SourceId { get; init; } = "";
    public string Kind { get; init; } = "";
    public double FromMs { get; init; }
    public double ToMs { get; init; }
    public string? Search { get; init; }
    public int? Cursor { get; init; }
    public int Limit { get; init; } = 4;

    /// <summary>检查可从归档查询的证据类别。</summary>
    public static bool IsSupportedKind(string? kind) => kind is "Danmu" or "Translation" or "LiveMarker" or "SuperChat";
}
