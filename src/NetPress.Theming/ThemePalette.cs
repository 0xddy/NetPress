using System.Text.Json;
using NetPress.Themes;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary>
/// <see cref="IThemePalette"/>：从合并后的 <c>settings</c>（核心默认 → 父 → 子 → 变体 → 用户，与 <see cref="ThemeRuntime.Settings"/> 同一份）
/// 读出设计预设——<c>color.palette</c>、<c>typography.fontSizes</c>、<c>typography.fontFamilies</c>、<c>spacing.spacingSizes</c>。
/// 槽的值优先读 <c>value</c>（NetPress 的 theme.json 用它），也认 WordPress 风格的 <c>color</c> / <c>size</c> / <c>fontFamily</c>；
/// <c>name</c> 没写就用 slug。slug 不合法（见 <see cref="TokenCss.IsSlug"/>）的槽跳过：class 名与令牌名都由它拼出来。
/// </summary>
public sealed class ThemePalette : IThemePalette
{
    /// <summary><c>color.palette</c> 在 <c>settings</c> 里的路径。</summary>
    public const string ColorsPath = "color.palette";

    /// <summary><c>typography.fontSizes</c> 在 <c>settings</c> 里的路径。</summary>
    public const string FontSizesPath = "typography.fontSizes";

    /// <summary><c>typography.fontFamilies</c> 在 <c>settings</c> 里的路径。</summary>
    public const string FontFamiliesPath = "typography.fontFamilies";

    /// <summary><c>spacing.spacingSizes</c> 在 <c>settings</c> 里的路径。</summary>
    public const string SpacingPath = "spacing.spacingSizes";

    private readonly ThemeRuntime _runtime;

    /// <summary>创建调色板。</summary>
    /// <param name="runtime">主题运行时。</param>
    public ThemePalette(ThemeRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
    }

    /// <inheritdoc />
    public IReadOnlyList<ThemePreset> Colors => Read(_runtime.Settings, ColorsPath, "color");

    /// <inheritdoc />
    public IReadOnlyList<ThemePreset> FontSizes => Read(_runtime.Settings, FontSizesPath, "size");

    /// <inheritdoc />
    public IReadOnlyList<ThemePreset> FontFamilies => Read(_runtime.Settings, FontFamiliesPath, "fontFamily");

    /// <inheritdoc />
    public IReadOnlyList<ThemePreset> Spacing => Read(_runtime.Settings, SpacingPath, "size");

    /// <summary>读一组预设。</summary>
    /// <param name="settings">合并后的 <c>settings</c>。</param>
    /// <param name="path">点路径（<c>color.palette</c>……）。</param>
    /// <param name="alias">除了 <c>value</c> 之外还认的值键（<c>color</c> / <c>size</c>）。</param>
    /// <returns>预设，按声明顺序。</returns>
    public static IReadOnlyList<ThemePreset> Read(JsonElement? settings, string path, string alias)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(alias);
        if (StyleMerge.Get(settings, path) is not { ValueKind: JsonValueKind.Array } array)
        {
            return [];
        }

        var presets = new List<ThemePreset>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("slug", out var slug) || slug.ValueKind != JsonValueKind.String
                || slug.GetString() is not { Length: > 0 } name || !TokenCss.IsSlug(name))
            {
                continue;
            }

            if ((Text(item, "value") ?? Text(item, alias)) is not { Length: > 0 } value)
            {
                continue;
            }

            presets.Add(new ThemePreset(name, Text(item, "name") ?? name, value));
        }

        return presets;
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
