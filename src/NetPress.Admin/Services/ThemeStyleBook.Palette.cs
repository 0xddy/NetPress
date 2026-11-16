using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Themes;

namespace NetPress.Admin.Services;

internal static partial class ThemeStyleBook
{
    private static Dictionary<string, object?>[] PaletteViews(ThemePaletteOrigins palette, IStringLocalizer translator, string? image)
    {
        var themeColors = Swatches(palette.ThemeColors, gradient: false);
        var overview = Card("theme-colors", translator["SiteEditor.StyleColors"].Value, themeColors);
        var cards = new List<Dictionary<string, object?>>();
        Add("theme-colors", translator["ThemeDesign.StyleBookThemeColors"].Value, themeColors);
        Add("theme-gradients", translator["ThemeDesign.StyleBookThemeGradients"].Value, Swatches(palette.ThemeGradients, gradient: true));
        Add("custom-colors", translator["ThemeDesign.StyleBookCustomColors"].Value, Swatches(palette.CustomColors, gradient: false));
        Add("custom-gradients", translator["ThemeDesign.StyleBookCustomGradients"].Value, Swatches(palette.CustomGradients, gradient: true));
        if (palette.ThemeDuotones.Count > 0)
        {
            cards.Add(new Dictionary<string, object?>
            {
                ["id"] = "duotones",
                ["label"] = translator["ThemeDesign.StyleBookDuotones"].Value,
                ["duotones"] = palette.ThemeDuotones.Select(preset =>
                {
                    var label = translator[preset.Name].Value;
                    var tree = image is null ? null : new BlockTree
                    {
                        Blocks = [Node("core/image", new JsonObject
                        {
                            ["src"] = image, ["alt"] = label,
                            ["duotone"] = new JsonArray(preset.Shadow, preset.Highlight),
                        })],
                    };
                    return new Dictionary<string, object?>
                    {
                        ["label"] = label,
                        ["tree"] = tree?.ToJson(),
                        ["swatches"] = new[]
                        {
                            Swatch(preset.Shadow, preset.Shadow, preset.Shadow, gradient: false),
                            Swatch(preset.Highlight, preset.Highlight, preset.Highlight, gradient: false),
                        },
                    };
                }).ToArray(),
            });
        }
        Add("default-colors", translator["ThemeDesign.StyleBookDefaultColors"].Value, Swatches(palette.DefaultColors, gradient: false));
        Add("default-gradients", translator["ThemeDesign.StyleBookDefaultGradients"].Value, Swatches(palette.DefaultGradients, gradient: true));
        return
        [
            new() { ["id"] = "np-style-book-color-overview", ["kind"] = "color-overview", ["cards"] = new[] { overview } },
            new() { ["id"] = "np-style-book-colors", ["kind"] = "color", ["cards"] = cards },
        ];

        void Add(string id, string label, Dictionary<string, object?>[] swatches)
        {
            if (swatches.Length > 0)
                cards.Add(Card(id, label, swatches));
        }

        Dictionary<string, object?>[] Swatches(IReadOnlyList<ThemePreset> presets, bool gradient) =>
            [.. presets.Where(preset => !gradient || BlockGradient.IsValid(preset.Value))
                .Select(preset => Swatch(preset.Slug, translator[preset.Name].Value, preset.Value, gradient))];
    }

    private static Dictionary<string, object?> Card(string id, string label, Dictionary<string, object?>[] swatches) =>
        new() { ["id"] = id, ["label"] = label, ["editable"] = true, ["swatches"] = swatches };

    private static Dictionary<string, object?> Swatch(string slug, string label, string value, bool gradient) =>
        new()
        {
            ["slug"] = slug,
            ["label"] = label,
            // 颜色表达式沿用已编译的预设类，字面值可直接展示各来源的实际颜色。
            ["value"] = gradient || BlockDuotone.TryColor(value, out _) ? value : null,
            ["gradient"] = gradient,
        };
}
