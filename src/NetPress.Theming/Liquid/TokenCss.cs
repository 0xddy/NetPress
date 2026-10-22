using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NetPress.Theming.Liquid;

/// <summary>
/// 把 theme.json 的 <c>settings</c>（调色板、字体、字号、布局、间距）编译成 CSS 自定义属性：
/// <c>--np-color-primary</c>、<c>--np-font-family-body</c>、<c>--np-font-size-xl</c>、<c>--np-layout-content</c>、<c>--np-spacing-1</c>。
/// 父主题在前、子主题在后，同名令牌后者覆盖。<c>styles</c> 的默认样式编译随阶段 4 加入。
/// </summary>
public static class TokenCss
{
    /// <summary>编译。</summary>
    /// <param name="settingsChain">各主题的 settings，父主题在前。</param>
    /// <returns>CSS；没有任何令牌为 <see langword="null"/>。</returns>
    public static string? Compile(IEnumerable<JsonElement?> settingsChain)
    {
        ArgumentNullException.ThrowIfNull(settingsChain);
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var settings in settingsChain)
        {
            if (settings is not { ValueKind: JsonValueKind.Object } root)
            {
                continue;
            }

            if (root.TryGetProperty("color", out var color) && color.ValueKind == JsonValueKind.Object && color.TryGetProperty("palette", out var palette))
            {
                AddSlugValues(tokens, "color", palette);
            }

            if (root.TryGetProperty("typography", out var typography) && typography.ValueKind == JsonValueKind.Object)
            {
                if (typography.TryGetProperty("fontFamilies", out var families))
                {
                    AddSlugValues(tokens, "font-family", families);
                }

                if (typography.TryGetProperty("fontSizes", out var sizes))
                {
                    AddSlugValues(tokens, "font-size", sizes);
                }
            }

            if (root.TryGetProperty("layout", out var layout) && layout.ValueKind == JsonValueKind.Object)
            {
                if (layout.TryGetProperty("contentSize", out var content) && content.ValueKind == JsonValueKind.String)
                {
                    tokens["layout-content"] = content.GetString()!;
                }

                if (layout.TryGetProperty("wideSize", out var wide) && wide.ValueKind == JsonValueKind.String)
                {
                    tokens["layout-wide"] = wide.GetString()!;
                }
            }

            if (root.TryGetProperty("spacing", out var spacing) && spacing.ValueKind == JsonValueKind.Object && spacing.TryGetProperty("scale", out var scale) && scale.ValueKind == JsonValueKind.Array)
            {
                var index = 1;
                foreach (var step in scale.EnumerateArray())
                {
                    if (step.ValueKind == JsonValueKind.String)
                    {
                        tokens["spacing-" + index.ToString(CultureInfo.InvariantCulture)] = step.GetString()!;
                    }

                    index++;
                }
            }
        }

        if (tokens.Count == 0)
        {
            return null;
        }

        var css = new StringBuilder(":root{");
        foreach (var (name, value) in tokens)
        {
            css.Append("--np-").Append(name).Append(':').Append(Sanitize(value)).Append(';');
        }

        return css.Append('}').ToString();
    }

    private static void AddSlugValues(Dictionary<string, string> tokens, string prefix, JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("slug", out var slug) && slug.ValueKind == JsonValueKind.String
                && item.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String
                && IsSlug(slug.GetString()!))
            {
                tokens[prefix + "-" + slug.GetString()] = value.GetString()!;
            }
        }
    }

    private static bool IsSlug(string slug)
    {
        if (slug.Length == 0)
        {
            return false;
        }

        foreach (var c in slug)
        {
            if (!(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>令牌值进 <c>&lt;style&gt;</c>：去掉能提前结束样式块或注入规则的字符。</summary>
    private static string Sanitize(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c is '<' or '>' or '{' or '}' or ';' or '\\' || char.IsControl(c))
            {
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }
}
