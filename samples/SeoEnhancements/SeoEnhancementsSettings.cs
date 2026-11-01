using System.Text.Json.Serialization;

namespace NetPress.Samples.SeoEnhancements;

/// <summary>SEO 增强示例的后台设置。</summary>
public sealed class SeoEnhancementsSettings
{
    /// <summary>设置键，与插件 ID 相同。</summary>
    public const string Key = "netpress.samples.seoenhancements";

    /// <summary>允许内置站点地图包含公开分类法，默认开启。</summary>
    public bool IncludeTaxonomies { get; set; } = true;

    /// <summary>在公开文章和页面单页追加面包屑 JSON-LD，默认开启。</summary>
    public bool Breadcrumbs { get; set; } = true;
}

/// <summary>设置的源生成 JSON 序列化上下文。</summary>
[JsonSerializable(typeof(SeoEnhancementsSettings))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class SeoEnhancementsJsonContext : JsonSerializerContext;
