using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Icons;

namespace NetPress.Blocks;

/// <summary>目录图标在 SVG 上投影外观，外层仅保留锚点、对齐、外边距与作者自定义样式。</summary>
public sealed class IconBlock : BlockRenderer
{
    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var registry = context.Services.GetService<IIconRegistry>() ?? Icons.CoreIcons.Default;
        var name = context.Block.GetString("icon");
        if (name is null || registry.Find(name) is not { } icon)
            return ValueTask.FromResult(Html.Empty);
        var svg = XElement.Parse(icon.Content);
        var classes = new List<string>();
        var colors = BlockColors.Build(context.Definition, context.Attrs, classes);
        var padding = BlockSpacing.Build(context.Definition.Supports with { Margin = [] }, context.Attrs, classes);
        var borders = BlockBorder.Declarations(context.Attrs);
        if (borders.TryGetValue("border-color", out var color))
        {
            classes.Add("has-border-color");
            if (color.StartsWith("var(--np-color-", StringComparison.Ordinal))
                classes.Add("has-" + color[15..^1] + "-border-color");
        }
        var border = string.Join(';', borders.Select(static pair => pair.Key + ":" + pair.Value));
        var supportsStyle = string.Join(';', new[] { colors, padding, border }.Where(static value => !string.IsNullOrEmpty(value)));
        var outerStyle = (context.WrapperAttributes.Style ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var declaration in supportsStyle.Split(';', StringSplitOptions.RemoveEmptyEntries))
            outerStyle.Remove(declaration);
        var authored = (context.Block.GetString("className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var outer = context.WrapperAttributes with
        {
            Classes = [.. context.WrapperAttributes.Classes.Where(value => authored.Contains(value) || !classes.Contains(value, StringComparer.Ordinal))],
            Style = string.Join(';', outerStyle),
        };
        if (BlockCss.Length(context.Block.GetString("width")) is { } width)
            supportsStyle = Append(supportsStyle, "width:" + width);
        if (context.Attrs.ValueKind == JsonValueKind.Object && context.Attrs.TryGetProperty("rotation", out var rotation) &&
            rotation.ValueKind == JsonValueKind.Number && rotation.TryGetDouble(out var degrees) && double.IsFinite(degrees) && degrees != 0)
        {
            supportsStyle = Append(supportsStyle, "rotate:" + Math.Truncate(degrees).ToString(CultureInfo.InvariantCulture) + "deg");
        }
        if (context.Block.GetBoolean("flipHorizontal"))
            classes.Add("is-flip-horizontal");
        if (context.Block.GetBoolean("flipVertical"))
            classes.Add("is-flip-vertical");
        var ownClasses = ((string?)svg.Attribute("class") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (ownClasses.Length + classes.Count > 0)
            svg.SetAttributeValue("class", string.Join(' ', ownClasses.Concat(classes).Distinct(StringComparer.Ordinal)));
        if (supportsStyle.Length > 0)
            svg.SetAttributeValue("style", supportsStyle);
        var label = context.Block.GetString("ariaLabel") ?? "";
        if (label == "0")
            label = "";
        svg.SetAttributeValue("focusable", label.Length == 0 ? "false" : null);
        svg.SetAttributeValue("aria-hidden", label.Length == 0 ? "true" : null);
        svg.SetAttributeValue("role", label.Length > 0 ? "img" : null);
        svg.SetAttributeValue("aria-label", label.Length > 0 ? label : null);
        return ValueTask.FromResult(new Html("<div" + outer.ToAttributes("np-block-icon wp-block-icon") + ">" + svg.ToString(SaveOptions.DisableFormatting) + "</div>\n"));
    }

    private static string Append(string style, string value) => style.Length == 0 ? value : style + ";" + value;
}
