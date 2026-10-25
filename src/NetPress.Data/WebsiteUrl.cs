namespace NetPress.Data;

/// <summary>
/// 用户的「站点」与评论的作者网址（WordPress 的 <c>user_url</c> / <c>comment_author_url</c>）共用的规范化：去空白，没写协议的补 <c>http://</c>
/// （同 esc_url_raw），只认 http(s) 的绝对地址，最长 <see cref="MaxLength"/> 个字符。
/// </summary>
public static class WebsiteUrl
{
    /// <summary>最长字符数（同 WordPress 的 <c>comment_author_url</c> 列）。</summary>
    public const int MaxLength = 200;

    /// <summary>规范化一个网址。</summary>
    /// <param name="input">填的值。</param>
    /// <param name="url">规范化后的网址；空为 <see langword="null"/>。</param>
    /// <param name="error">不合法时的整句错误。</param>
    /// <returns>空或合法为 <see langword="true"/>。</returns>
    public static bool TryNormalize(string? input, out string? url, out string? error)
    {
        url = null;
        error = null;
        var value = input?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "http://" + value;
        }

        if (value.Length > MaxLength)
        {
            error = $"网址最长 {MaxLength} 个字符";
            return false;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host.Length == 0)
        {
            error = "网址不合法";
            return false;
        }

        url = value;
        return true;
    }
}
