using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetPress.Localization;
using NetPress.Themes;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary>
/// <see cref="IThemePalette"/>：从合并后的 <c>settings</c>（核心默认 → 父 → 子 → 变体 → 用户，与 <see cref="ThemeRuntime.Settings"/> 同一份）
/// 读出设计预设——<c>color.palette</c>、<c>typography.fontSizes</c>、<c>typography.fontFamilies</c>、<c>spacing.spacingSizes</c>。
/// 槽的值优先读 <c>value</c>（NetPress 的 theme.json 用它），也认 WordPress 风格的 <c>color</c> / <c>size</c> / <c>fontFamily</c>；
/// <c>name</c> 没写就用 slug。slug 不合法（见 <see cref="TokenCss.IsSlug"/>）的槽跳过：class 名与令牌名都由它拼出来。
/// </summary>
public sealed partial class ThemePalette : IThemePalette
{
    private static readonly IReadOnlyDictionary<string, string> DefaultViewports =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["mobile"] = "480px", ["tablet"] = "782px" });

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> ViewportBreakpoints => ReadViewportBreakpoints(_runtime.Settings);

    internal static IReadOnlyDictionary<string, string> ReadViewportBreakpoints(JsonElement? settings)
    {
        var viewport = StyleMerge.Get(settings, "viewport");
        var mobile = ReadBreakpoint(viewport, "mobile");
        var tablet = ReadBreakpoint(viewport, "tablet");
        if (mobile is null && tablet is null)
            return DefaultViewports;

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (mobile is { } small)
            result["mobile"] = small.Size;
        if (tablet is { } medium && (mobile is null || mobile.Value.Pixels < medium.Pixels))
            result["tablet"] = medium.Size;
        return result;
    }

    private static (string Size, double Pixels)? ReadBreakpoint(JsonElement? viewport, string device)
    {
        if (StyleMerge.Get(viewport, device) is not { ValueKind: JsonValueKind.String } raw || raw.GetString()?.Trim() is not { } size)
            return null;
        var match = ViewportLength().Match(size);
        if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) || !double.IsFinite(amount))
            return null;
        var pixels = match.Groups[2].Value == "px" ? amount : amount * 16;
        return double.IsFinite(pixels) ? (size, pixels) : null;
    }

    [GeneratedRegex(@"\A([0-9]+|[0-9]*\.[0-9]+)(px|em|rem)\z")]
    private static partial Regex ViewportLength();

    /// <inheritdoc />
    public bool SupportsStickyPosition => StyleMerge.Get(_runtime.Settings, "position.sticky")?.ValueKind == JsonValueKind.True;

    /// <inheritdoc />
    public ThemeFluidTypography? FluidTypography => FluidFontSizes.AuthorRange(_runtime.Settings);

    /// <inheritdoc />
    public string ResolveCustomFontSize(string size) => FluidFontSizes.AuthorValue(size, FluidTypography);

    /// <inheritdoc />
    public bool ImageLightboxEnabled => ImageLightboxSetting("enabled") == JsonValueKind.True;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, bool> ImageLightboxVariants
    {
        get
        {
            var variants = new Dictionary<string, bool>(StringComparer.Ordinal);
            if (StyleMerge.Get(_runtime.Settings, "blocks.core/image.variations") is { ValueKind: JsonValueKind.Object } values)
            {
                foreach (var item in values.EnumerateObject())
                {
                    if (StyleMerge.Get(item.Value, "lightbox.enabled") is { ValueKind: JsonValueKind.True or JsonValueKind.False } enabled)
                        variants[item.Name] = enabled.GetBoolean();
                }
            }
            return variants;
        }
    }

    /// <inheritdoc />
    public bool CanEditImageLightbox => ImageLightboxSetting("allowEditing") != JsonValueKind.False;

    private JsonValueKind? ImageLightboxSetting(string name) =>
        (StyleMerge.Get(_runtime.Settings, "blocks.core/image.lightbox." + name) ?? StyleMerge.Get(_runtime.Settings, "lightbox." + name))?.ValueKind;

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
    public IReadOnlyList<string>? SpacingUnits => StyleMerge.Get(_runtime.Settings, "spacing.units") is { ValueKind: JsonValueKind.Array } units
        ? [.. units.EnumerateArray().Where(static unit => unit.ValueKind == JsonValueKind.String).Select(static unit => unit.GetString()!).Where(static unit => !string.IsNullOrWhiteSpace(unit)).Distinct(StringComparer.Ordinal)] : null;

    /// <inheritdoc />
    public IReadOnlyList<ThemePreset> Gradients => ReadGradients(_runtime.Settings);

    /// <inheritdoc />
    public ThemePaletteOrigins Origins
    {
        get
        {
            var (theme, user, effective) = _runtime.PaletteLayers();
            var (themeColors, customColors) = OriginPresets(theme, user, effective, ColorsPath, "color");
            var (themeGradients, customGradients) = OriginPresets(theme, user, effective, "color.gradients", "gradient");
            var duotone = StyleMerge.Get(theme, "color.duotone");
            return new ThemePaletteOrigins(
                themeColors, themeGradients, customColors, customGradients,
                [.. ReadDuotoneItems(StyleMerge.Get(duotone, "theme") ?? duotone)],
                StyleMerge.Get(effective, "color.defaultPalette")?.ValueKind == JsonValueKind.True
                    ? [.. DefaultColors.Select(static color => new ThemePreset(color.Slug, color.Slug, color.Value))] : [],
                StyleMerge.Get(effective, "color.defaultGradients")?.ValueKind == JsonValueKind.True ? [.. DefaultGradients] : []);
        }
    }

    private static (ThemePreset[] Theme, ThemePreset[] Custom) OriginPresets(
        JsonElement? theme, JsonElement? user, JsonElement? effective, string path, string alias)
    {
        var declared = Read(theme, path, alias);
        var declaredSlugs = declared.Select(static preset => preset.Slug).ToHashSet(StringComparer.Ordinal);
        var markedCustom = StyleMerge.Get(user, path) is { ValueKind: JsonValueKind.Array } entries
            ? entries.EnumerateArray()
                .Where(static entry => entry.ValueKind == JsonValueKind.Object && StyleMerge.Get(entry, "npCustom")?.ValueKind == JsonValueKind.True)
                .Select(static entry => Text(entry, "slug")).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : [];
        var custom = Read(user, path, alias)
            .Where(preset => markedCustom.Contains(preset.Slug) || !declaredSlugs.Contains(preset.Slug)).ToArray();
        var values = Read(effective, path, alias).GroupBy(static preset => preset.Slug, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.Last(), StringComparer.Ordinal);
        return ([.. declared.Select(preset => markedCustom.Contains(preset.Slug) ? preset : values.GetValueOrDefault(preset.Slug, preset))], custom);
    }

    /// <inheritdoc />
    public IReadOnlyList<ThemePreset> Shadows => ReadShadows(_runtime.Settings);

    internal static IReadOnlyList<ThemePreset> ReadShadows(JsonElement? settings, bool forStyles = false)
    {
        if (StyleMerge.Get(settings, "shadow") is not { ValueKind: JsonValueKind.Object })
            return [];
        var defaults = forStyles || StyleMerge.Get(settings, "shadow.defaultPresets")?.ValueKind != JsonValueKind.False;
        var slots = defaults ? NetPress.Blocks.BlockShadow.Defaults.ToDictionary(static preset => preset.Slug, StringComparer.Ordinal)
            : new Dictionary<string, ThemePreset>(StringComparer.Ordinal);
        foreach (var preset in Read(settings, "shadow.presets", "shadow"))
        {
            if (NetPress.Blocks.BlockShadow.Css(preset.Value) is { } css)
                slots[preset.Slug] = preset with { Value = css };
        }
        return [.. slots.Values];
    }

    // WordPress 允许主题隐藏默认色板，但仍给已保存的核心颜色生成 CSS。
    private static readonly (string Slug, string Value)[] DefaultColors =
    [
        ("black", "#000000"),
        ("cyan-bluish-gray", "#abb8c3"),
        ("white", "#ffffff"),
        ("pale-pink", "#f78da7"),
        ("vivid-red", "#cf2e2e"),
        ("luminous-vivid-orange", "#ff6900"),
        ("luminous-vivid-amber", "#fcb900"),
        ("light-green-cyan", "#7bdcb5"),
        ("vivid-green-cyan", "#00d084"),
        ("pale-cyan-blue", "#8ed1fc"),
        ("vivid-cyan-blue", "#0693e3"),
        ("vivid-purple", "#9b51e0"),
    ];

    internal static IReadOnlyList<ThemePreset> ReadColorsForStyles(JsonElement? settings)
    {
        var declared = Read(settings, ColorsPath, "color");
        if (StyleMerge.Get(settings, "color.defaultPalette")?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return declared;

        var slots = DefaultColors.ToDictionary(static item => item.Slug,
            static item => new ThemePreset(item.Slug, item.Slug, item.Value), StringComparer.Ordinal);
        foreach (var item in declared)
            slots[item.Slug] = item;
        return [.. slots.Values];
    }

    /// <inheritdoc />
    public (string? Background, string? Text) GlobalColors
    {
        get
        {
            var (styles, settings) = _runtime.GlobalStyleValues();
            var colors = ReadColorsForStyles(settings);
            return (Resolve("color.background"), Resolve("color.text"));

            string? Resolve(string path)
            {
                if (StyleMerge.Get(styles, path) is not { ValueKind: JsonValueKind.String } raw || raw.GetString() is not { } value)
                    return null;

                var css = TokenCss.Sanitize(value).Trim();
                var normalized = NetPress.Blocks.BlockElements.StoredColor(css);
                const string prefix = "var:preset|color|";
                if (normalized?.StartsWith(prefix, StringComparison.Ordinal) == true)
                    css = colors.FirstOrDefault(color => color.Slug == normalized[prefix.Length..])?.Value ?? "";
                else if (colors.FirstOrDefault(color => color.Slug == css) is { } preset)
                    css = preset.Value;

                return css.Length > 0 ? TokenCss.Sanitize(css) : null;
            }
        }
    }

    // WordPress 隐藏默认渐变时仍输出这些 CSS 变量，已有文章中的预设类可以继续使用。
    private static readonly ThemePreset[] DefaultGradients =
    [
        new("vivid-cyan-blue-to-vivid-purple", I18n.Mark("GradientPreset.VividCyanBlueToVividPurple"), "linear-gradient(135deg,rgb(6,147,227) 0%,rgb(155,81,224) 100%)"),
        new("light-green-cyan-to-vivid-green-cyan", I18n.Mark("GradientPreset.LightGreenCyanToVividGreenCyan"), "linear-gradient(135deg,rgb(122,220,180) 0%,rgb(0,208,130) 100%)"),
        new("luminous-vivid-amber-to-luminous-vivid-orange", I18n.Mark("GradientPreset.LuminousVividAmberToLuminousVividOrange"), "linear-gradient(135deg,rgb(252,185,0) 0%,rgb(255,105,0) 100%)"),
        new("luminous-vivid-orange-to-vivid-red", I18n.Mark("GradientPreset.LuminousVividOrangeToVividRed"), "linear-gradient(135deg,rgb(255,105,0) 0%,rgb(207,46,46) 100%)"),
        new("very-light-gray-to-cyan-bluish-gray", I18n.Mark("GradientPreset.VeryLightGrayToCyanBluishGray"), "linear-gradient(135deg,rgb(238,238,238) 0%,rgb(169,184,195) 100%)"),
        new("cool-to-warm-spectrum", I18n.Mark("GradientPreset.CoolToWarmSpectrum"), "linear-gradient(135deg,rgb(74,234,220) 0%,rgb(151,120,209) 20%,rgb(207,42,186) 40%,rgb(238,44,130) 60%,rgb(251,105,98) 80%,rgb(254,248,76) 100%)"),
        new("blush-light-purple", I18n.Mark("GradientPreset.BlushLightPurple"), "linear-gradient(135deg,rgb(255,206,236) 0%,rgb(152,150,240) 100%)"),
        new("blush-bordeaux", I18n.Mark("GradientPreset.BlushBordeaux"), "linear-gradient(135deg,rgb(254,205,165) 0%,rgb(254,45,45) 50%,rgb(107,0,62) 100%)"),
        new("luminous-dusk", I18n.Mark("GradientPreset.LuminousDusk"), "linear-gradient(135deg,rgb(255,203,112) 0%,rgb(199,81,192) 50%,rgb(65,88,208) 100%)"),
        new("pale-ocean", I18n.Mark("GradientPreset.PaleOcean"), "linear-gradient(135deg,rgb(255,245,203) 0%,rgb(182,227,212) 50%,rgb(51,167,181) 100%)"),
        new("electric-grass", I18n.Mark("GradientPreset.ElectricGrass"), "linear-gradient(135deg,rgb(202,248,128) 0%,rgb(113,206,126) 100%)"),
        new("midnight", I18n.Mark("GradientPreset.Midnight"), "linear-gradient(135deg,rgb(2,3,129) 0%,rgb(40,116,252) 100%)"),
    ];

    internal static IReadOnlyList<ThemePreset> ReadGradients(JsonElement? settings, bool forStyles = false)
    {
        var declared = Read(settings, "color.gradients", "gradient").Where(static preset => NetPress.Blocks.BlockGradient.IsValid(preset.Value));
        var defaults = StyleMerge.Get(settings, "color.defaultGradients");
        if (defaults?.ValueKind != JsonValueKind.True && !(forStyles && defaults?.ValueKind == JsonValueKind.False))
            return [.. declared];

        var slots = DefaultGradients.ToDictionary(static item => item.Slug, StringComparer.Ordinal);
        foreach (var item in declared)
            slots[item.Slug] = item;
        return [.. slots.Values];
    }

    private static readonly ThemeDuotonePreset[] DefaultDuotones =
    [
        new("dark-grayscale", I18n.Mark("Duotone.DarkGrayscale"), "#000000", "#7f7f7f"),
        new("grayscale", I18n.Mark("Duotone.Grayscale"), "#000000", "#ffffff"),
        new("purple-yellow", I18n.Mark("Duotone.PurpleYellow"), "#8c00b7", "#fcff41"),
        new("blue-red", I18n.Mark("Duotone.BlueRed"), "#000097", "#ff4747"),
        new("midnight", I18n.Mark("Duotone.Midnight"), "#000000", "#00a5ff"),
        new("magenta-yellow", I18n.Mark("Duotone.MagentaYellow"), "#c7005a", "#fff278"),
        new("purple-green", I18n.Mark("Duotone.PurpleGreen"), "#a60072", "#67ff66"),
        new("blue-orange", I18n.Mark("Duotone.BlueOrange"), "#1900d8", "#ffa96b"),
    ];

    /// <inheritdoc />
    public bool SupportsCustomDuotone => ImageColorSetting("customDuotone")?.ValueKind != JsonValueKind.False;

    /// <inheritdoc />
    public IReadOnlyList<ThemeDuotonePreset> Duotones => ReadDuotones(_runtime.Settings, "core/image");

    /// <inheritdoc />
    public IReadOnlyDictionary<string, ThemeDuotonePreset?> BlockDuotones => _runtime.BlockDuotones;

    internal static Dictionary<string, ThemeDuotonePreset?> ReadBlockDuotones(JsonElement? styles, JsonElement? settings)
    {
        var result = new Dictionary<string, ThemeDuotonePreset?>(StringComparer.Ordinal);
        if (StyleMerge.Get(styles, "blocks") is not { ValueKind: JsonValueKind.Object } blocks)
            return result;
        foreach (var block in blocks.EnumerateObject())
        {
            if (block.Name is not ("core/image" or "core/cover" or "core/avatar" or "core/site-logo" or "core/post-featured-image" or "core/post-author"))
                continue;
            var presets = ReadDuotones(settings, block.Name);
            Add(block.Name, block.Value, presets);
            if (StyleMerge.Get(block.Value, "variations") is not { ValueKind: JsonValueKind.Object } variants)
                continue;
            foreach (var variant in variants.EnumerateObject())
                Add(block.Name + "/" + variant.Name, variant.Value, presets);
        }
        return result;

        void Add(string key, JsonElement style, IReadOnlyList<ThemeDuotonePreset> presets)
        {
            if (StyleMerge.Get(style, "filter.duotone") is not { } filter)
                return;
            if (filter.ValueKind == JsonValueKind.String && BlockGlobalStyles.DuotoneSlug(filter.GetString()) is { } slug)
                result[key] = slug == "unset" ? null : presets.FirstOrDefault(preset => preset.Slug == slug);
            else if (ReadPair(filter, key, key) is { } custom)
                result[key] = custom;
        }
    }

    private static IReadOnlyList<ThemeDuotonePreset> ReadDuotones(JsonElement? settings, string block)
    {
        var result = new Dictionary<string, ThemeDuotonePreset>(StringComparer.Ordinal);
        var enabled = StyleMerge.Get(settings, "blocks." + block + ".color.defaultDuotone") ?? StyleMerge.Get(settings, "color.defaultDuotone");
        if (enabled?.ValueKind == JsonValueKind.True)
        {
            foreach (var preset in DefaultDuotones)
                result[preset.Slug] = preset;
        }
        ReadList(StyleMerge.Get(settings, "color.duotone"));
        ReadList(StyleMerge.Get(settings, "blocks." + block + ".color.duotone"));
        return [.. result.Values];

        void ReadList(JsonElement? value)
        {
            if (value is { ValueKind: JsonValueKind.Object } origin)
            {
                if (enabled?.ValueKind == JsonValueKind.True)
                    ReadList(StyleMerge.Get(origin, "default"));
                ReadList(StyleMerge.Get(origin, "theme"));
                ReadList(StyleMerge.Get(origin, "custom"));
            }
            foreach (var preset in ReadDuotoneItems(value))
                result[preset.Slug] = preset;
        }
    }

    private static IEnumerable<ThemeDuotonePreset> ReadDuotoneItems(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Array } array)
            yield break;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && Text(item, "slug") is { } slug && TokenCss.IsSlug(slug) &&
                item.TryGetProperty("colors", out var colors) && ReadPair(colors, slug, Text(item, "name") ?? slug) is { } preset)
            {
                yield return preset;
            }
        }
    }

    private static ThemeDuotonePreset? ReadPair(JsonElement colors, string slug, string name) =>
        colors.ValueKind == JsonValueKind.Array && colors.GetArrayLength() == 2 &&
        colors[0].ValueKind == JsonValueKind.String && colors[1].ValueKind == JsonValueKind.String &&
        NetPress.Blocks.BlockDuotone.TryColor(colors[0].GetString(), out _) && NetPress.Blocks.BlockDuotone.TryColor(colors[1].GetString(), out _)
            ? new ThemeDuotonePreset(slug, name, colors[0].GetString()!, colors[1].GetString()!) : null;

    private JsonElement? ImageColorSetting(string name) =>
        StyleMerge.Get(_runtime.Settings, "blocks.core/image.color." + name) ?? StyleMerge.Get(_runtime.Settings, "color." + name);

    /// <inheritdoc />
    public IReadOnlyList<ThemePreset> FontSizes => _runtime.EditorFontSizes;

    /// <inheritdoc />
    public IReadOnlyList<ThemePreset> FontFamilies
    {
        get
        {
            var settings = _runtime.Settings;
            var disabled = TokenCss.DisabledFontFamilies(settings).ToHashSet(StringComparer.Ordinal);
            return [.. Read(settings, FontFamiliesPath, "fontFamily").Where(preset => !disabled.Contains(preset.Slug))];
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ThemePreset> Spacing => Read(_runtime.Settings, SpacingPath, "size");

    /// <inheritdoc />
    public IReadOnlyList<ThemePreset> ButtonWidths => ReadButtonWidths(_runtime.Settings);

    internal static IReadOnlyList<ThemePreset> ReadButtonWidths(JsonElement? settings)
    {
        const string path = "dimensions.dimensionSizes";
        var presets = NetPress.Blocks.BlockButtonWidth.Defaults.ToDictionary(item => item.Slug, StringComparer.Ordinal);
        foreach (var preset in Read(settings, path, "size").Concat(Read(settings, "blocks.core/button." + path, "size")))
        {
            if (NetPress.Blocks.BlockBorder.IsLength(preset.Value))
                presets[preset.Slug] = preset;
        }
        return [.. presets.Values];
    }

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
