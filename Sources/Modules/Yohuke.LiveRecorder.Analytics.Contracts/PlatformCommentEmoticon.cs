namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>投稿评论中由平台提供的表情标记与图片地址。</summary>
public sealed record PlatformCommentEmoticon(string Text, string Url)
{
    public const int MAX_COUNT = 64;
    public const int MAX_TEXT_LENGTH = 128;
    public const int MAX_URL_LENGTH = 2048;

    /// <summary>判断内容是否为带方括号的表情标记。</summary>
    public static bool IsMarker(string? text) => text is { Length: >= 3 and <= MAX_TEXT_LENGTH } &&
        text[0] == '[' && text[^1] == ']';

    /// <summary>将平台 CDN 地址整理为可在归档页中使用的 HTTPS 地址。</summary>
    public static string? NormalizeUrl(string? url)
    {
        if (url is not { Length: > 0 and <= MAX_URL_LENGTH })
        {
            return null;
        }
        var source = url.StartsWith("//", StringComparison.Ordinal) ? "https:" + url : url;
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.HostNameType != UriHostNameType.Dns || !uri.IdnHost.EndsWith(".hdslb.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var secure = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1, Fragment = "" }.Uri.AbsoluteUri;
        return secure.Length <= MAX_URL_LENGTH ? secure : null;
    }
}
