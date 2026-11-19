using Microsoft.Extensions.Localization;

namespace NetPress.Contents;

/// <summary>WordPress 文章形式。标准形式没有术语，其余形式由固定的术语别名表示。</summary>
public static class PostFormats
{
    /// <summary>站内分类法名，WXR 使用 post_format。</summary>
    public const string Taxonomy = "post-format";

    /// <summary>未指定形式。</summary>
    public const string Standard = "standard";

    /// <summary>可分配的非标准形式，与 WordPress 核心顺序一致。</summary>
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly<string>(["aside", "chat", "gallery", "link", "image", "quote", "status", "video", "audio"]);

    /// <summary>从已存术语别名读取形式；未知或没有术语时返回标准形式。</summary>
    public static string FromSlug(string? slug) =>
        slug is not null && slug.StartsWith("post-format-", StringComparison.Ordinal) && All.Contains(slug["post-format-".Length..], StringComparer.Ordinal)
            ? slug["post-format-".Length..] : Standard;

    /// <summary>按当前请求语言显示文章形式的名称。</summary>
    /// <param name="format">文章形式。</param>
    /// <param name="translator">核心资源翻译器。</param>
    /// <returns>形式名称。</returns>
    public static string Label(string format, IStringLocalizer translator) => format switch
    {
        "aside" => translator["PostFormat.Aside"].Value,
        "audio" => translator["PostFormat.Audio"].Value,
        "chat" => translator["PostFormat.Chat"].Value,
        "gallery" => translator["Classic.FormatGallery"].Value,
        "image" => translator["PostFormat.Image"].Value,
        "link" => translator["PostFormat.Link"].Value,
        "quote" => translator["PostFormat.Quote"].Value,
        "status" => translator["PostFormat.Status"].Value,
        "video" => translator["PostFormat.Video"].Value,
        _ => translator["PostFormat.Standard"].Value,
    };
}
