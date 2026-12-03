namespace Yohuke.LiveRecorder.Infrastructure.DataCollection;

/// <summary>同一主播档案中一个 UID 的一种已观测署名。</summary>
internal sealed class VideoCommentAuthorAlias
{
    internal const string COLLECTION = "platform_video_comment_authors";

    public string Id { get; init; } = "";
    public string StreamerId { get; init; } = "";
    public string Uid { get; init; } = "";
    public string Name { get; init; } = "";
    public string NormalizedName { get; init; } = "";
    public string[] Terms { get; init; } = [];
    public DateTime FirstVisibleAtUtc { get; init; }
}
