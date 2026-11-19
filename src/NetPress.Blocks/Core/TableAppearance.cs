using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>表格的颜色与边框属于内层 table；外层 figure 保留作者排版、间距和区块身份。</summary>
internal static class TableAppearance
{
    internal static BlockWrapperAttributes Build(BlockDefinition definition, JsonElement attrs)
    {
        var classes = new List<string>();
        var declarations = new List<string>();
        if (BlockColors.Build(definition, attrs, classes) is { } colors)
            declarations.Add(colors);
        if (ImageEffects.SupportsBorder(definition))
        {
            var radius = definition.Supports.BorderControls.Contains("radius", StringComparer.Ordinal) || definition.Attribute("borderRadius") is not null;
            var border = BlockBorder.Declarations(attrs).Where(item => radius || !item.Key.Contains("radius", StringComparison.Ordinal));
            foreach (var (property, value) in border)
            {
                declarations.Add(property + ":" + value);
                if (property == "border-color")
                {
                    classes.Add("has-border-color");
                    if (value.StartsWith("var(--np-color-", StringComparison.Ordinal))
                        classes.Add("has-" + value[15..^1] + "-border-color");
                }
            }
        }
        var css = definition.Attribute("customCss") is not null && attrs.TryGetProperty("customCss", out var raw) && raw.ValueKind == JsonValueKind.String ? raw.GetString() : null;
        if (BlockCss.Declarations(css) is { } inline)
        {
            classes.Add("has-custom-css");
            declarations.Add(inline);
        }
        else if (BlockCss.Scoped(css) is { } scoped)
        {
            classes.Add("has-custom-css");
            classes.Add(scoped.ClassName);
        }
        return new BlockWrapperAttributes(classes, null) { Style = declarations.Count > 0 ? string.Join(';', declarations) : null };
    }
}
