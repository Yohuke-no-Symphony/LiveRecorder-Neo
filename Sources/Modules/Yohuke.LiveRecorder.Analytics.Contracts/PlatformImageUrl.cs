namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>规范化平台归档使用的 B 站 CDN 图片地址。</summary>
public static class PlatformImageUrl
{
    public const int MAX_LENGTH = 2048;

    /// <summary>返回可在归档页中使用的 HTTPS 图片地址。</summary>
    public static string? Normalize(string? url)
    {
        if (url is not { Length: > 0 and <= MAX_LENGTH })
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
        return secure.Length <= MAX_LENGTH ? secure : null;
    }
}
