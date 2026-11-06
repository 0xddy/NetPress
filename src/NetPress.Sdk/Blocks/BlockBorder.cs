using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>段落与标题的边框投影，供主题、渲染与 WordPress 迁移共用。</summary>
public static partial class BlockBorder
{
    private static readonly (string Key, string Prefix)[] Edges = [
        ("borderTop", "border-top"), ("borderRight", "border-right"),
        ("borderBottom", "border-bottom"), ("borderLeft", "border-left"),
    ];
    private static readonly (string Key, string Property)[] Corners = [
        ("all", "border-radius"), ("topLeft", "border-top-left-radius"), ("topRight", "border-top-right-radius"),
        ("bottomLeft", "border-bottom-left-radius"), ("bottomRight", "border-bottom-right-radius"),
    ];

    /// <summary>接受非负长度或零，单位与边框面板保持一致。</summary>
    public static bool IsLength(string? value) => value is { Length: > 0 and <= 64 } && Length().IsMatch(value);

    /// <summary>参考站边框弹层提供的线型。</summary>
    public static bool IsLineStyle(string? value) => value is "solid" or "dashed" or "dotted" or "none";

    /// <summary>把有效十六进制色或主题预设整理为本站 CSS 值。</summary>
    public static string? Color(string? value)
    {
        if (value is null || value.Length > 256)
            return null;
        if (Hex().IsMatch(value))
            return value;
        var preset = Preset().Match(value);
        return preset.Success ? "var(--np-color-" + preset.Groups["slug"].Value + ")" : null;
    }

    /// <summary>只投影合法的边框与圆角声明，返回顺序与 WordPress 静态 HTML 一致。</summary>
    public static IReadOnlyDictionary<string, string> Declarations(JsonElement attrs)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (attrs.ValueKind != JsonValueKind.Object)
            return result;
        AddEdge("border", "border");
        if (attrs.TryGetProperty("borderRadius", out var radius) && radius.ValueKind == JsonValueKind.Object)
        {
            foreach (var (key, property) in Corners)
            {
                if (Text(radius, key) is { } size && IsLength(size))
                    result[property] = size;
            }
        }
        foreach (var (key, prefix) in Edges)
            AddEdge(key, prefix);
        return result;

        void AddEdge(string key, string prefix)
        {
            if (!attrs.TryGetProperty(key, out var edge) || edge.ValueKind != JsonValueKind.Object)
                return;
            if (Color(Text(edge, "color")) is { } color)
                result[prefix + "-color"] = color;
            if (Text(edge, "style") is { } style && IsLineStyle(style))
                result[prefix + "-style"] = style;
            if (Text(edge, "width") is { } width && IsLength(width))
                result[prefix + "-width"] = width;
        }
    }

    private static string? Text(JsonElement record, string key) =>
        record.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"\A(?:0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex Length();
    [GeneratedRegex(@"\A#(?:[a-fA-F0-9]{3,4}|[a-fA-F0-9]{6}|[a-fA-F0-9]{8})\z")]
    private static partial Regex Hex();
    [GeneratedRegex(@"\A(?:var:preset\|color\|(?<slug>[a-z0-9][a-z0-9-]*)|var\(--np-color-(?<slug>[a-z0-9][a-z0-9-]*)\))\z")]
    private static partial Regex Preset();
}
