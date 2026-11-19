using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>核心图片的边框和阴影落在 img 上，外层 figure 保留布局与作者类名。</summary>
internal static class ImageEffects
{
    internal static bool TargetsImage(string name) => name is "core/image" or "core/post-featured-image";

    internal static bool SupportsBorder(BlockDefinition definition) => definition.Attributes.Any(static attribute => attribute.Name is "border" or "borderTop" or "borderRight" or "borderBottom" or "borderLeft" or "borderRadius")
        || definition.Supports.BorderControls.Any(static value => value is "color" or "width" or "style" or "radius");

    internal static BlockWrapperAttributes Build(BlockDefinition definition, JsonElement attrs, bool includeShadow = true)
    {
        var classes = new List<string>();
        var declarations = new List<string>();
        if (SupportsBorder(definition))
        {
            var border = BlockBorder.Declarations(attrs);
            if (border.TryGetValue("border-color", out var color))
            {
                classes.Add("has-border-color");
                if (color.StartsWith("var(--np-color-", StringComparison.Ordinal))
                    classes.Add("has-" + color[15..^1] + "-border-color");
            }
            declarations.AddRange(border.Select(static entry => entry.Key + ":" + entry.Value));
        }
        if (includeShadow && definition.Supports.Shadow && attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty("shadow", out var value)
            && value.ValueKind == JsonValueKind.String && BlockShadow.Css(value.GetString()) is { } shadow)
        {
            declarations.Add("box-shadow:" + shadow);
        }
        return new BlockWrapperAttributes(classes, null) { Style = declarations.Count > 0 ? string.Join(';', declarations) : null };
    }
}
