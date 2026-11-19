using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>区块内部链接、标题与按钮的颜色设置。只为已知元素和状态生成样式。</summary>
public static partial class BlockElements
{
    private static readonly string[] Targets = ["link", "heading", "h1", "h2", "h3", "h4", "h5", "h6", "button"];
    private const string Link = "& a:where(:not(.np-button,.wp-element-button,.wp-block-button__link))";
    private const string LinkSelf = "&:where(a:not(.np-button,.wp-element-button,.wp-block-button__link))";
    private const string Buttons = "& :is(.np-button,.wp-element-button,.wp-block-button__link)";
    private const string Headings = "& h1,& h2,& h3,& h4,& h5,& h6";
    private const string ColorPrefix = "var(--np-color-";

    /// <summary>把合法的主题预设或十六进制色转成 WordPress 文章中的颜色值。</summary>
    public static string? StoredColor(string? value)
    {
        var css = CssColor(value);
        return css?.StartsWith(ColorPrefix, StringComparison.Ordinal) == true
            ? "var:preset|color|" + css[ColorPrefix.Length..^1] : css;
    }

    /// <summary>返回可用于 WXR 与主题的元素设置，省略无属性的目标。</summary>
    public static JsonObject? Normalize(JsonElement elements)
    {
        if (elements.ValueKind != JsonValueKind.Object)
            return null;
        var result = new JsonObject();
        foreach (var name in Targets)
        {
            if (!elements.TryGetProperty(name, out var entry) || entry.ValueKind != JsonValueKind.Object)
                continue;
            var target = new JsonObject();
            if (Colors(entry, name != "link") is { } palette)
                target["color"] = palette;
            if (name == "link" && entry.TryGetProperty(":hover", out var hover) && Colors(hover, false) is { } hoverColor)
                target[":hover"] = new JsonObject { ["color"] = hoverColor };
            if (target.Count > 0)
                result[name] = target;
        }
        return result.Count > 0 ? result : null;
    }

    /// <summary>读取目标的默认文字颜色，并解析为 NetPress CSS 预设。</summary>
    public static string? TextColor(JsonElement elements, string target) =>
        Targets.Contains(target, StringComparer.Ordinal) && elements.ValueKind == JsonValueKind.Object && elements.TryGetProperty(target, out var entry) &&
        entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("color", out var color)
            ? CssColor(Text(color, "text")) : null;

    /// <summary>为单个区块生成局部类和样式表；类不会作为作者的额外类名保存。</summary>
    public static (string ClassName, string Stylesheet)? Scoped(JsonElement elements)
    {
        var rules = Rules(elements);
        if (rules.Length == 0)
            return null;
        var name = BlockCss.ScopeName("elements|" + rules);
        return (name, rules.Replace("&", "." + name, StringComparison.Ordinal));
    }

    /// <summary>为主题中的引用生成元素规则，保持手写的 blockquote 独立。</summary>
    public static string ThemeStyles(JsonElement elements) => Rules(elements).Replace("&", ".np-block-quote", StringComparison.Ordinal);

    private static string Rules(JsonElement elements)
    {
        var source = Normalize(elements);
        if (source is null)
            return "";
        var css = new StringBuilder();
        foreach (var (target, entry) in source)
        {
            var selector = target switch { "link" => Link, "heading" => Headings, "button" => Buttons, _ => "& " + target };
            Rule(css, selector, entry?["color"] as JsonObject);
            if (target == "link")
            {
                Rule(css, LinkSelf, entry?["color"] as JsonObject);
                Rule(css, Link + ":hover", entry?[":hover"]?["color"] as JsonObject);
                Rule(css, LinkSelf + ":hover", entry?[":hover"]?["color"] as JsonObject);
            }
        }
        return css.ToString();
    }

    private static void Rule(StringBuilder css, string selector, JsonObject? colors)
    {
        if (colors is null)
            return;
        var values = new List<string>();
        foreach (var (name, value) in colors)
        {
            var raw = value!.GetValue<string>();
            if (name == "gradient")
                values.Add("background-image:" + GradientCss(raw));
            else
                values.Add((name == "text" ? "color:" : "background-color:") + BlockBorder.Color(raw));
        }
        css.Append(selector).Append('{').AppendJoin(';', values).Append('}');
    }

    private static JsonObject? Colors(JsonElement entry, bool background)
    {
        if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("color", out var color) || color.ValueKind != JsonValueKind.Object)
            return null;
        var result = new JsonObject();
        if (StoredColor(Text(color, "text")) is { } text)
            result["text"] = text;
        if (background && StoredColor(Text(color, "background")) is { } solid)
            result["background"] = solid;
        if (background && Text(color, "gradient") is { } raw && GradientCss(raw) is { } gradient)
        {
            const string prefix = "var(--np-gradient-";
            result["gradient"] = gradient.StartsWith(prefix, StringComparison.Ordinal) ? "var:preset|gradient|" + gradient[prefix.Length..^1] : gradient;
        }
        return result.Count > 0 ? result : null;
    }

    private static string? CssColor(string? value)
    {
        if (value is { Length: <= 256 } && WpColorPreset().Match(value) is { Success: true } match)
            value = "var:preset|color|" + match.Groups["slug"].Value;
        return BlockBorder.Color(value);
    }

    private static string? GradientCss(string raw)
    {
        if (BlockGradient.IsValid(raw))
            return raw;
        if (raw.Length > 256)
            return null;
        var preset = GradientPreset().Match(raw);
        return preset.Success ? "var(--np-gradient-" + preset.Groups["slug"].Value + ")" : null;
    }

    private static string? Text(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"\Avar\(--wp--preset--color--(?<slug>[a-z0-9][a-z0-9-]*)\)\z")]
    private static partial Regex WpColorPreset();

    [GeneratedRegex(@"\A(?:var:preset\|gradient\|(?<slug>[a-z0-9][a-z0-9-]*)|var\((?:--np-gradient-|--wp--preset--gradient--)(?<slug>[a-z0-9][a-z0-9-]*)\))\z")]
    private static partial Regex GradientPreset();
}
