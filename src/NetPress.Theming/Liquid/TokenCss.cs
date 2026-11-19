using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NetPress.Theming.Liquid;

/// <summary>
/// 把合并后的 <c>settings</c> 编译成 CSS 自定义属性（16「theme.json」）：<c>color.palette → --np-color-{slug}</c>、<c>typography.fontFamilies → --np-font-family-{slug}</c>、
/// <c>typography.fontSizes → --np-font-size-{slug}</c>、<c>layout.contentSize / wideSize → --np-layout-content / --np-layout-wide</c>、<c>spacing.scale → --np-spacing-{序号}</c>、<c>spacing.spacingSizes → --np-spacing-{slug}</c>。
/// 值经 <see cref="Sanitize"/> 清洗（去掉能逃出 style 块的字符）。
/// </summary>
public static class TokenCss
{
    /// <summary>按层合并（后面的覆盖前面的，数组按 slug 合并）再编译。</summary>
    /// <param name="settingsChain">从底到顶的各层 <c>settings</c>。</param>
    /// <returns><c>:root{…}</c>；一个令牌都没有为 <see langword="null"/>。</returns>
    public static string? Compile(IEnumerable<JsonElement?> settingsChain)
    {
        ArgumentNullException.ThrowIfNull(settingsChain);
        return Compile(StyleMerge.Merge(settingsChain));
    }

    /// <summary>编译一份合并好的 <c>settings</c>。</summary>
    /// <param name="settings">合并后的 <c>settings</c>。</param>
    /// <returns><c>:root{…}</c>；一个令牌都没有为 <see langword="null"/>。</returns>
    public static string? Compile(JsonElement? settings)
    {
        if (settings is not { ValueKind: JsonValueKind.Object } root)
        {
            return null;
        }

        var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var preset in ThemePalette.ReadColorsForStyles(root))
            tokens["color-" + preset.Slug] = preset.Value;

        if (root.TryGetProperty("typography", out var typography) && typography.ValueKind == JsonValueKind.Object)
        {
            if (typography.TryGetProperty("fontFamilies", out var families))
            {
                AddSlugValues(tokens, "font-family", families, "fontFamily");
                foreach (var slug in DisabledFontFamilies(root))
                {
                    var key = "font-family-" + slug;
                    if (!tokens.TryGetValue(key, out var stack))
                        continue;
                    var comma = stack.IndexOf(',', StringComparison.Ordinal);
                    tokens[key] = comma < 0 ? "sans-serif" : stack[(comma + 1)..].Trim();
                }
            }

            if (typography.TryGetProperty("fontSizes", out var sizes))
            {
                AddSlugValues(tokens, "font-size", sizes, "size");
            }

            // WordPress 的兼容字号来自块库样式，主题可以覆盖这些令牌。
            if (StyleMerge.Get(settings, "typography.defaultFontSizes")?.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                tokens.TryAdd("font-size-normal", "16px");
                tokens.TryAdd("font-size-huge", "42px");
                tokens.TryAdd("font-size-regular", "1em");
                tokens.TryAdd("font-size-larger", "2.625em");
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

        if (StyleMerge.Get(root, "spacing.spacingSizes") is { } spacingSizes)
        {
            AddSlugValues(tokens, "spacing", spacingSizes, "size");
        }

        var gradients = ThemePalette.ReadGradients(settings, forStyles: true);
        foreach (var preset in ThemePalette.ReadShadows(settings, forStyles: true))
            tokens["shadow-" + preset.Slug] = preset.Value;
        if (tokens.Count == 0 && gradients.Count == 0)
        {
            return null;
        }

        var css = new StringBuilder(":root{");
        foreach (var (name, value) in tokens)
        {
            css.Append("--np-").Append(name).Append(':').Append(Sanitize(value)).Append(';');
        }

        foreach (var preset in gradients)
        {
            css.Append("--wp--preset--gradient--").Append(preset.Slug).Append(':').Append(preset.Value).Append(';');
        }
        return css.Append('}').ToString();
    }

    /// <summary>slug 是否合法（小写字母、数字、连字符）。</summary>
    /// <param name="slug">slug。</param>
    /// <returns>合法为 <see langword="true"/>。</returns>
    public static bool IsSlug(string slug)
    {
        ArgumentNullException.ThrowIfNull(slug);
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

    /// <summary>去掉能逃出 style 块或声明的字符（<c>&lt; &gt; { } ; \</c> 与控制字符）。</summary>
    /// <param name="value">值。</param>
    /// <returns>清洗后的值。</returns>
    public static string Sanitize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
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

    internal static IEnumerable<string> DisabledFontFamilies(JsonElement? settings)
    {
        if (StyleMerge.Get(settings, "typography.disabledFontFamilies") is not { ValueKind: JsonValueKind.Array } disabled)
            yield break;
        foreach (var item in disabled.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } slug && IsSlug(slug))
                yield return slug;
        }
    }

    private static void AddSlugValues(Dictionary<string, string> tokens, string prefix, JsonElement array, string alias)
    {
        if (array.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("slug", out var slug) && slug.ValueKind == JsonValueKind.String
                && ((item.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String)
                    || (item.TryGetProperty(alias, out value) && value.ValueKind == JsonValueKind.String))
                && IsSlug(slug.GetString()!))
            {
                tokens[prefix + "-" + slug.GetString()] = value.GetString()!;
            }
        }
    }
}
