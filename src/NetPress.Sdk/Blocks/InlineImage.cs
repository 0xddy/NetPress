using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>WordPress 行内图片的安全保存格式。图片对象嵌在富文本中，宽度可独立编辑。</summary>
public static partial class InlineImage
{
    /// <summary>由附件地址、替代文本、附件标记与像素宽度生成行内 HTML；无有效地址时返回空。</summary>
    public static string? Markup(string? src, string? alt, string? classes, string? style)
    {
        if (!IsSafeSource(src))
            return null;
        var image = new StringBuilder("<img");
        if (classes is { Length: <= 4096 } && AttachmentClass().Match(classes) is { Success: true } attachment)
            image.Append(" class=\"").Append(attachment.Groups["id"].Value).Append('"');
        if (Width(style) is { } width)
            image.Append(" style=\"width: ").Append(width).Append(";\"");
        image.Append(" src=\"").Append(WebUtility.HtmlEncode(src)).Append("\" alt=\"").Append(WebUtility.HtmlEncode(alt ?? "")).Append("\">");
        return image.ToString();
    }

    /// <summary>从已有图片样式中仅取有效像素宽度，供经典 HTML 和区块编辑器往返。</summary>
    public static string? Width(string? style) => style is { Length: <= 4096 } && PixelWidth().Match(style) is { Success: true } width ?
        width.Groups["size"].Value + "px" : null;

    /// <summary>校验可在文章中显示的站内或 HTTP(S) 图片地址。</summary>
    public static bool IsSafeSource([NotNullWhen(true)] string? url)
    {
        if (url is not { Length: > 0 and <= 4096 } || url != url.Trim() || url.Any(char.IsControl) || url.IndexOfAny(['\\', '"', '<', '>']) >= 0)
            return false;
        return url[0] == '/' ? !url.StartsWith("//", StringComparison.Ordinal) :
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0 && uri.UserInfo.Length == 0;
    }

    [GeneratedRegex(@"(?:^|\s)(?<id>wp-image-[1-9][0-9]*)(?=\s|$)")]
    private static partial Regex AttachmentClass();
    [GeneratedRegex(@"(?:^|;)\s*width\s*:\s*(?<size>[1-9][0-9]{0,8}(?:\.[0-9]{1,4})?)px\s*(?=;|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PixelWidth();
}
