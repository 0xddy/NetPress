using System.Security.Cryptography;
using System.Text;

namespace NetPress.Blocks;

/// <summary>按主题与公开别名区分导航覆盖层模板组件。同名模板可属于不同主题。</summary>
public static class NavigationOverlayTemplate
{
    /// <summary>模板正文的内部内容类型。</summary>
    public const string Type = "navigation-overlay";

    /// <summary>模板所属主题字段。</summary>
    public const string ThemeField = "overlay_theme";

    /// <summary>WordPress 模板组件在主题内的公开别名。</summary>
    public const string SlugField = "overlay_slug";

    /// <summary>由当前主题解析 slug 或 theme//slug；无效引用与其它主题的引用返回空。</summary>
    public static string? ResolveSlug(string? reference, string? activeTheme)
    {
        if (!ValidPart(activeTheme) || string.IsNullOrEmpty(reference))
            return null;
        var separator = reference.IndexOf("//", StringComparison.Ordinal);
        if (separator >= 0 && !reference.AsSpan(0, separator).SequenceEqual(activeTheme))
            return null;
        var slug = Uri.UnescapeDataString(separator < 0 ? reference : reference[(separator + 2)..]);
        return ValidPart(slug) ? slug : null;
    }

    /// <summary>内容存储的唯一别名；公开 WXR 保留作者的主题和原始别名。</summary>
    public static string StorageSlug(string theme, string slug) =>
        "overlay-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(theme + "//" + slug)));

    private static bool ValidPart(string? text) => text is { Length: > 0 and <= 200 } && text is not ("." or "..") &&
        text.All(static c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.');
}
