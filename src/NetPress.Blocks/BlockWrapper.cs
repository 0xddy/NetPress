using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>
/// supports 包装：按定义的 <see cref="BlockSupports"/> 与区块属性算出根元素的 class 与 id（相当于 WordPress 的 <c>get_block_wrapper_attributes</c>）。
/// 读的是「隐含属性」——定义里不声明、编辑器按 supports 写进 attrs 的：<c>align</c>、<c>backgroundColor</c>、<c>textColor</c>、<c>padding</c>、
/// <c>marginTop</c> / <c>marginBottom</c>、<c>anchor</c>、<c>className</c>，以及样式变体 <c>style</c>（要在样式注册表里登记过）。
/// 值都按白名单或正则过滤，不会把任意字符串写进 HTML。
/// </summary>
public static partial class BlockWrapper
{
    /// <summary>算包装属性。</summary>
    /// <param name="definition">定义。</param>
    /// <param name="attrs">属性（已补缺省值）。</param>
    /// <param name="styles">区块样式注册表；没有时任何合法的变体名都放行。</param>
    /// <returns>包装属性。</returns>
    public static BlockWrapperAttributes Build(BlockDefinition definition, JsonElement attrs, IBlockStyleRegistry? styles)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var supports = definition.Supports;
        var classes = new List<string>();

        // none = 没有对齐 class（图片的缺省）；只认定义 supports 里声明过的值
        if (supports.Align.Count > 0 && Text(attrs, "align") is { } align && !string.Equals(align, "none", StringComparison.Ordinal) && supports.Align.Contains(align, StringComparer.Ordinal) && Slug().IsMatch(align))
        {
            classes.Add("align" + align);
        }

        if (supports.BackgroundColor && Text(attrs, "backgroundColor") is { } background && Slug().IsMatch(background))
        {
            classes.Add("has-background");
            classes.Add($"has-{background}-background-color");
        }

        if (supports.TextColor && Text(attrs, "textColor") is { } color && Slug().IsMatch(color))
        {
            classes.Add("has-text-color");
            classes.Add($"has-{color}-color");
        }

        if (supports.Padding && Text(attrs, "padding") is { } padding && Slug().IsMatch(padding))
        {
            classes.Add($"has-padding-{padding}");
        }

        if (supports.Margin.Contains("top", StringComparer.Ordinal) && Text(attrs, "marginTop") is { } top && Slug().IsMatch(top))
        {
            classes.Add($"has-margin-top-{top}");
        }

        if (supports.Margin.Contains("bottom", StringComparer.Ordinal) && Text(attrs, "marginBottom") is { } bottom && Slug().IsMatch(bottom))
        {
            classes.Add($"has-margin-bottom-{bottom}");
        }

        if (Text(attrs, "style") is { } style && Slug().IsMatch(style) && (styles is null || styles.For(definition.Name).Any(s => string.Equals(s.Name, style, StringComparison.Ordinal))))
        {
            classes.Add("is-style-" + style);
        }

        if (supports.ClassName && Text(attrs, "className") is { } custom)
        {
            foreach (var token in custom.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (ClassToken().IsMatch(token) && !classes.Contains(token, StringComparer.Ordinal))
                {
                    classes.Add(token);
                }
            }
        }

        var id = supports.Anchor && Text(attrs, "anchor") is { } anchor && Anchor().IsMatch(anchor) ? anchor : null;
        var typography = BlockTypography.Build(supports, attrs);
        return classes.Count == 0 && id is null && typography is null
            ? BlockWrapperAttributes.None
            : new BlockWrapperAttributes(classes, id) { Style = typography };
    }

    private static string? Text(JsonElement attrs, string name) =>
        attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // 预设槽名：主题 theme.json 的 slug，间距常是数字（20 / 40），所以允许数字开头
    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex Slug();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]*$")]
    private static partial Regex ClassToken();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$")]
    private static partial Regex Anchor();
}
