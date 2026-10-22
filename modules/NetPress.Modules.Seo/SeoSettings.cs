using System.Text.Json.Serialization;

namespace NetPress.Modules.Seo;

/// <summary>SEO 设置（设置键 <see cref="Key"/>，通用设置存储里一行 JSON）。</summary>
public sealed class SeoSettings
{
    /// <summary>设置键。</summary>
    public const string Key = "netpress.seo";

    /// <summary>站点的 X / Twitter 账号（<c>@site</c>），出 <c>twitter:site</c>；空不出。</summary>
    public string? TwitterSite { get; set; }

    /// <summary>没有特色图时的默认分享图（站内路径或绝对 URL）；空不出 <c>og:image</c>。</summary>
    public string? DefaultImage { get; set; }

    /// <summary>搜索结果页 <c>noindex</c>（默认开）。</summary>
    public bool NoIndexSearch { get; set; } = true;

    /// <summary>第 2 页起的列表页 <c>noindex</c>（默认关）。</summary>
    public bool NoIndexPaged { get; set; }

    /// <summary>输出 Open Graph 与 Twitter 卡片（默认开）。</summary>
    public bool OpenGraph { get; set; } = true;

    /// <summary>输出 schema.org 结构化数据（JSON-LD，默认开）。</summary>
    public bool StructuredData { get; set; } = true;
}

/// <summary>SEO 设置的序列化上下文。</summary>
[JsonSerializable(typeof(SeoSettings))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class SeoJsonContext : JsonSerializerContext;
