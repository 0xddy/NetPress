using System.Text.Json;
using System.Text.RegularExpressions;
using NetPress.Themes;

namespace NetPress.Blocks;

/// <summary>
/// supports 包装：按定义的 <see cref="BlockSupports"/> 与区块属性算出根元素的 class 与 id（相当于 WordPress 的 <c>get_block_wrapper_attributes</c>）。
/// 读的是「隐含属性」——定义里不声明、编辑器按 supports 写进 attrs 的：<c>align</c>、<c>backgroundColor</c>、<c>textColor</c>、<c>padding</c>、
/// <c>customBackgroundColor</c> / <c>customTextColor</c>、四边 <c>paddingTop</c> / <c>customPaddingTop</c> 与 <c>marginTop</c> / <c>customMarginTop</c> 等间距、
/// <c>minHeight</c> / <c>minWidth</c>、<c>anchor</c>、<c>className</c>，以及样式变体 <c>style</c>（要在样式注册表里登记过）。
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
        => Build(definition, attrs, styles, stickyPosition: false);

    internal static BlockWrapperAttributes Build(BlockDefinition definition, JsonElement attrs, IBlockStyleRegistry? styles, bool stickyPosition, IThemePalette? palette = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var supports = definition.Supports;
        var table = definition.Name == "core/table";
        var supportsCss = definition.Attribute("customCss") is not null;
        var classes = new List<string>();
        if (BlockTypography.Fits(supports, attrs))
            classes.Add("has-fit-text");
        if (supports.AspectRatio && BlockDimensions.Ratio(attrs) is { } ratio && ratio != "auto")
            classes.Add("has-aspect-ratio");
        if (BlockLayout.ReadSpan(attrs) is { } gridSpan)
            classes.Add(gridSpan.ClassName);
        if (definition.Name is not ("core/cover" or "core/navigation") && BlockLayout.Build(definition, attrs) is { } layout)
        {
            classes.Add("is-layout-" + layout.Mode);
            classes.Add(layout.ClassName);
        }

        // none = 没有对齐 class（图片的缺省）；只认定义 supports 里声明过的值
        if (supports.Align.Count > 0 && Text(attrs, "align") is { } align && !string.Equals(align, "none", StringComparison.Ordinal) && supports.Align.Contains(align, StringComparer.Ordinal) && Slug().IsMatch(align))
        {
            classes.Add("align" + align);
        }

        // 文字区块沿用旧 align 表示文字对齐，整块宽度独立保存。
        var width = Text(attrs, "blockWidth");
        var hasWidth = width is "wide" or "full" && definition.Attribute("blockWidth")?.Values.Contains(width, StringComparer.Ordinal) == true;
        if (hasWidth)
            classes.Add("align" + width);

        var colors = table ? null : BlockColors.Build(definition, attrs, classes);

        var spacing = BlockSpacing.Build(supports, attrs, classes, table: table);

        if (Text(attrs, "style") is { } style && Slug().IsMatch(style) && (styles is null || styles.For(definition.Name).Any(s => string.Equals(s.Name, style, StringComparison.Ordinal))))
        {
            classes.Add("is-style-" + style);
        }

        if (supports.ClassName && Text(attrs, "className") is { } custom)
        {
            foreach (var token in custom.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (hasWidth && token is "alignwide" or "alignfull")
                    continue;
                if (token != "has-fit-text" && !(supportsCss && token == "has-custom-css") && !((definition.Attribute("elements") is not null || supports.ElementColors.Count > 0) && token == "has-link-color") &&
                    !BlockCss.IsScopeClass(token) && ClassToken().IsMatch(token) && !classes.Contains(token, StringComparer.Ordinal))
                {
                    classes.Add(token);
                }
            }
        }

        var id = supports.Anchor && Text(attrs, "anchor") is { } anchor && Anchor().IsMatch(anchor) ? anchor : null;
        var inlineStyle = BlockTypography.Build(supports, attrs, palette);
        if (!ImageEffects.TargetsImage(definition.Name) && supports.Shadow && BlockShadow.Css(Text(attrs, "shadow")) is { } shadow)
            inlineStyle = inlineStyle is null ? "box-shadow:" + shadow : inlineStyle + ";box-shadow:" + shadow;
        if (BlockLayout.FlexItemCss(attrs) is { } flex)
            inlineStyle = inlineStyle is null ? flex : inlineStyle + ";" + flex;
        if (stickyPosition && Text(attrs, "position") == "sticky")
        {
            classes.Add("is-position-sticky");
            const string sticky = "position:sticky;top:0;z-index:10";
            inlineStyle = inlineStyle is null ? sticky : inlineStyle + ";" + sticky;
        }
        if (colors is not null)
        {
            inlineStyle = inlineStyle is null ? colors : inlineStyle + ";" + colors;
        }

        if (spacing is not null)
        {
            inlineStyle = inlineStyle is null ? spacing : inlineStyle + ";" + spacing;
        }

        if (BlockDimensions.Build(supports, attrs) is { } dimensions)
        {
            inlineStyle = inlineStyle is null ? dimensions : inlineStyle + ";" + dimensions;
        }

        if (supports.BlockGap && supports.BlockGapAxes && BlockLayout.GapAxes(attrs, definition.Name == "core/gallery") is { } gaps)
            inlineStyle = inlineStyle is null ? gaps : inlineStyle + ";" + gaps;
        if (supports.BlockGap && !supports.BlockGapAxes && !supports.Layout && BlockLayout.Gap(attrs) is { } gap)
        {
            var declaration = "--np-child-block-gap:" + gap;
            inlineStyle = inlineStyle is null ? declaration : inlineStyle + ";" + declaration;
        }
        if (definition.Name == "core/buttons" && BlockLayout.ButtonGaps(attrs) is { } buttonGaps)
            inlineStyle = inlineStyle is null ? buttonGaps : inlineStyle + ";" + buttonGaps;
        if (ImageEffects.TargetsImage(definition.Name))
        {
            if (ImageEffects.SupportsBorder(definition) && BlockBorder.Declarations(attrs).Count > 0 && !classes.Contains("has-custom-border", StringComparer.Ordinal))
                classes.Add("has-custom-border");
        }
        else if (!table && ImageEffects.SupportsBorder(definition))
        {
            var border = BlockBorder.Declarations(attrs);
            if (border.TryGetValue("border-color", out var color))
            {
                classes.Add("has-border-color");
                if (color.StartsWith("var(--np-color-", StringComparison.Ordinal))
                    classes.Add("has-" + color[15..^1] + "-border-color");
            }
            if (border.Count > 0)
            {
                var declarations = string.Join(';', border.Select(static entry => entry.Key + ":" + entry.Value));
                inlineStyle = inlineStyle is null ? declarations : inlineStyle + ";" + declarations;
            }
        }
        if (definition.Attribute("backgroundImage") is not null && BlockBackground.Declarations(attrs) is { } background)
            inlineStyle = inlineStyle is null ? background : inlineStyle + ";" + background;
        if ((definition.Attribute("elements") is not null || supports.ElementColors.Count > 0) && attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty("elements", out var elements))
        {
            if (BlockElements.TextColor(elements, "link") is not null)
                classes.Add("has-link-color");
            if (BlockElements.Scoped(elements) is { } scopedElements)
                classes.Add(scopedElements.ClassName);
        }
        var rawCss = supportsCss && !table ? Text(attrs, "customCss") : null;
        if (BlockCss.Declarations(rawCss) is { } css)
        {
            if (!classes.Contains("has-custom-css"))
                classes.Add("has-custom-css");
            inlineStyle = inlineStyle is null ? css : inlineStyle + ";" + css;
        }
        else if (BlockCss.Scoped(rawCss) is { } scoped)
        {
            classes.Add("has-custom-css");
            classes.Add(scoped.ClassName);
        }

        return classes.Count == 0 && id is null && inlineStyle is null
            ? BlockWrapperAttributes.None
            : new BlockWrapperAttributes(classes, id) { Style = inlineStyle };
    }

    private static string? Text(JsonElement attrs, string name) =>
        attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // 预设槽名：主题 theme.json 的 slug，间距常是数字（20 / 40），所以允许数字开头
    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex Slug();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]*$")]
    private static partial Regex ClassToken();

    [GeneratedRegex(@"\A[^\s#\p{Cc}\uFEFF]+\z")]
    private static partial Regex Anchor();
}
