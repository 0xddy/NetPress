using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>把容器布局转换为作用于直接子区块的样式，避免嵌套容器继承外层的尺寸。</summary>
internal static partial class BlockLayout
{
    internal sealed record Style(string ClassName, string Mode, string Css);

    internal static Style? Build(BlockSupports supports, JsonElement attrs)
    {
        if (!supports.Layout)
            return null;
        var layout = attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty("layout", out var value) ? value : default;
        if (layout.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))
            return null;
        if (layout.ValueKind == JsonValueKind.Object && layout.TryGetProperty("type", out var type) && type.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            return null;
        var mode = Text(layout, "type") ?? "default";
        if (mode is not ("default" or "constrained"))
            return null;
        var content = Length(Text(layout, "contentSize"));
        var wide = Length(Text(layout, "wideSize"));
        var justify = Text(layout, "justifyContent");
        justify = justify is "left" or "right" ? justify : "center";
        var left = Padding(supports, attrs, "Left");
        var right = Padding(supports, attrs, "Right");
        var gap = (supports.BlockGap ? Gap(attrs) : null) ?? "var(--np-style-block-gap,1.2rem)";

        // 固定顺序、仅 ASCII 的已校验值；前端使用同一编码，不依赖区块 ID 或请求次序。
        var signature = string.Join('|', mode, content ?? "", wide ?? "", justify, gap, left, right);
        var key = "np-layout-" + Convert.ToBase64String(Encoding.ASCII.GetBytes(signature)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var css = new StringBuilder('.' + key + ">*{--np-parent-block-gap:" + gap + ";");
        if (mode == "constrained")
        {
            css.Append("--np-parent-content:").Append(content ?? wide ?? "var(--np-layout-content,none)").Append(';');
            css.Append("--np-parent-wide:").Append(wide ?? content ?? "var(--np-layout-wide,none)").Append(';');
            css.Append("--np-parent-margin-left:").Append(justify == "left" ? "0" : "auto").Append(';');
            css.Append("--np-parent-margin-right:").Append(justify == "right" ? "0" : "auto").Append(';');
            css.Append("--np-parent-padding-left:").Append(left).Append(';');
            css.Append("--np-parent-padding-right:").Append(right).Append(';');
        }

        return new Style(key, mode == "default" ? "flow" : mode, css.Append('}').ToString());
    }

    private static string? Text(JsonElement attrs, string name) =>
        attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Length(string? value) => value is not null && SafeLength().IsMatch(value) ? value : null;

    internal static string? Gap(JsonElement attrs)
    {
        var preset = Text(attrs, "blockGap");
        return preset is not null && Slug().IsMatch(preset) ? "var(--np-spacing-" + preset + ")" : Length(Text(attrs, "customBlockGap"));
    }

    internal static string? ButtonGaps(JsonElement attrs)
    {
        if (attrs.ValueKind != JsonValueKind.Object || !attrs.TryGetProperty("buttonGap", out var gap))
            return null;
        var row = Spacing(Text(gap, "top"));
        var column = Spacing(Text(gap, "left"));
        return (row, column) switch
        {
            (not null, not null) => $"row-gap:{row};column-gap:{column}",
            (not null, null) => "row-gap:" + row,
            (null, not null) => "column-gap:" + column,
            _ => null,
        };

        static string? Spacing(string? value)
        {
            const string prefix = "var:preset|spacing|";
            if (value is null || value.Length > 128)
                return null;
            if (value.StartsWith(prefix, StringComparison.Ordinal) && Slug().IsMatch(value[prefix.Length..]))
                return "var(--np-spacing-" + value[prefix.Length..] + ")";
            return Length(value);
        }
    }

    private static string Padding(BlockSupports supports, JsonElement attrs, string side)
    {
        if (!supports.Padding)
            return "0px";
        var preset = Text(attrs, "padding" + side);
        var custom = Text(attrs, "customPadding" + side);
        if (preset is null && custom is null)
            preset = Text(attrs, "padding");
        if (preset is not null && Slug().IsMatch(preset))
            return "var(--np-spacing-" + preset + ",0px)";
        return Length(custom) ?? "0px";
    }

    [GeneratedRegex(@"\A(?:0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex SafeLength();

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]*\z")]
    private static partial Regex Slug();
}
