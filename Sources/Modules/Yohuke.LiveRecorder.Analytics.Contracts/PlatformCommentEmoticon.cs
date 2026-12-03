namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>投稿评论中由平台提供的表情标记与图片地址。</summary>
public sealed record PlatformCommentEmoticon(string Text, string Url)
{
    public const int MAX_COUNT = 64;
    public const int MAX_TEXT_LENGTH = 128;
    public const int MAX_URL_LENGTH = PlatformImageUrl.MAX_LENGTH;

    /// <summary>判断内容是否为带方括号的表情标记。</summary>
    public static bool IsMarker(string? text) => text is { Length: >= 3 and <= MAX_TEXT_LENGTH } &&
        text[0] == '[' && text[^1] == ']';

    /// <summary>将平台 CDN 地址整理为可在归档页中使用的 HTTPS 地址。</summary>
    public static string? NormalizeUrl(string? url) => PlatformImageUrl.Normalize(url);
}
