using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using NetPress.Icons;

namespace NetPress.Blocks;

/// <summary>品牌名称与经过安全投影的图形；Share 不参与插入器变体。</summary>
internal sealed record SocialService(string Name, string TitleKey, bool Variation, string Svg);

/// <summary>前后台共用的只读原生品牌资源，不按服务名读取文件或访问网络。</summary>
internal static class SocialServices
{
    private sealed record Catalog(IReadOnlyList<SocialService> All, FrozenDictionary<string, SocialService> Names);
    private static readonly Lazy<Catalog> Items = new(Load);

    internal static IReadOnlyList<SocialService> All => Items.Value.All;
    internal static SocialService Find(string name) => Items.Value.Names.GetValueOrDefault(name) ?? Items.Value.Names["share"];

    private static Catalog Load()
    {
        using var stream = typeof(SocialServices).Assembly.GetManifestResourceStream("NetPress.Blocks.SocialIcons.json")!;
        var rows = JsonSerializer.Deserialize(stream, SocialIconsJsonContext.Default.DictionaryStringSocialIconJson)!;
        var result = new List<SocialService>();
        XNamespace ns = "http://www.w3.org/2000/svg";
        foreach (var (name, data) in rows)
        {
            var svg = new XElement(ns + "svg", new XAttribute("viewBox", data.ViewBox));
            foreach (var part in data.Children)
            {
                var element = new XElement(ns + part.Tag);
                foreach (var (key, value) in part.Attrs)
                    element.SetAttributeValue(key, value);
                svg.Add(element);
            }
            var projected = IconSvg.Markup(svg.ToString(SaveOptions.DisableFormatting)) ?? throw new InvalidOperationException("社交图标资源无效"); // i18n: ignore
            var safe = XElement.Parse(projected);
            safe.SetAttributeValue("aria-hidden", "true");
            safe.SetAttributeValue("focusable", "false");
            result.Add(new SocialService(name, data.TitleKey, data.Variation, safe.ToString(SaveOptions.DisableFormatting)));
        }
        return new Catalog(result.AsReadOnly(), result.ToFrozenDictionary(item => item.Name, StringComparer.Ordinal));
    }
}

internal sealed class SocialIconJson
{
    public string TitleKey { get; set; } = "";
    public string ViewBox { get; set; } = "";
    public bool Variation { get; set; }
    public List<SocialIconPartJson> Children { get; set; } = [];
}

internal sealed class SocialIconPartJson
{
    public string Tag { get; set; } = "";
    public Dictionary<string, string> Attrs { get; set; } = [];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Dictionary<string, SocialIconJson>))]
internal sealed partial class SocialIconsJsonContext : JsonSerializerContext;
