using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>把 WordPress 的设备排版状态转换为局部样式，沿用区块排版的能力与值校验。</summary>
internal static class BlockViewportStyles
{
    private static readonly (string Key, string Condition)[] Viewports =
        [("@mobile", "(width <= 480px)"), ("@tablet", "(480px < width <= 782px)")];
    private static readonly string[] Typography =
        ["fontWeight", "fontStyle", "lineHeight", "letterSpacing", "textDecoration", "textTransform", "textIndent", "textColumns", "writingMode"];

    internal static (string ClassName, string Css)? Build(BlockSupports supports, JsonElement attrs, bool preview = false)
    {
        if (attrs.ValueKind != JsonValueKind.Object || !attrs.TryGetProperty("viewportStyles", out var states) || states.ValueKind != JsonValueKind.Object)
            return null;

        var values = new List<(string Key, string Condition, string Css)>();
        foreach (var (key, condition) in Viewports)
        {
            if (states.TryGetProperty(key, out var state) && state.ValueKind == JsonValueKind.Object &&
                state.TryGetProperty("typography", out var typography) && typography.ValueKind == JsonValueKind.Object &&
                BlockTypography.Build(supports, Project(typography)) is { } declarations)
            {
                values.Add((key, condition, declarations));
            }
        }
        if (values.Count == 0)
            return null;

        // 名称沿用区块局部样式命名规则，WXR 去掉渲染时类，仅保留注释里的设备值。
        var hash = 14695981039346656037UL;
        foreach (var character in "viewport|" + string.Join('|', values.Select(static v => v.Key + "{" + v.Css + "}")))
            hash = unchecked((hash ^ character) * 1099511628211UL);
        var className = "np-custom-css-" + hash.ToString("x16", CultureInfo.InvariantCulture);
        var css = new StringBuilder();
        foreach (var (_, condition, declarations) in values)
        {
            var important = string.Join(';', declarations.Split(';').Select(static declaration => declaration + "!important"));
            css.Append("@media ").Append(condition).Append('{').Append('.').Append(className);
            if (preview)
                css.Append(":not(.npe-canvas *)");
            css.Append('{').Append(important).Append("}}");
            if (preview)
            {
                css.Append("@container npe-canvas-width ").Append(condition).Append("{.npe-canvas .")
                    .Append(className).Append('{').Append(important).Append("}}");
            }
        }
        return (className, css.ToString());
    }

    private static JsonElement Project(JsonElement typography)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var name in Typography)
        {
            if (typography.TryGetProperty(name, out var value))
                result[name] = value.ValueKind == JsonValueKind.Number && name != "textColumns" ? value.GetRawText() : value;
        }
        if (Text(typography, "fontSize") is { } size)
        {
            if (Preset(size, "font-size") is { } slug)
                result["fontSize"] = slug;
            else
                result["customFontSize"] = size;
        }
        if (Text(typography, "fontFamily") is { } family)
            result["fontFamily"] = Preset(family, "font-family") ?? family;
        return JsonSerializer.SerializeToElement(result, BlockRenderer.JsonOptions);
    }

    private static string? Text(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Preset(string value, string type)
    {
        var native = "var:preset|" + type + "|";
        if (value.StartsWith(native, StringComparison.Ordinal))
            return value[native.Length..];
        var css = "var(--wp--preset--" + type + "--";
        return value.StartsWith(css, StringComparison.Ordinal) && value.EndsWith(')') ? value[css.Length..^1] : null;
    }
}
