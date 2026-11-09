using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Themes;

namespace NetPress.Theming.Liquid;

/// <summary>从合并后的站点设置生成用户字号预设，保留主题原有的 CSS 尺寸。</summary>
internal static class FluidFontSizes
{
    internal static JsonElement? Resolve(JsonElement? settings)
    {
        if (settings is not { ValueKind: JsonValueKind.Object } root ||
            StyleMerge.Get(root, "typography.fontSizes") is not { ValueKind: JsonValueKind.Array } sizes ||
            !sizes.EnumerateArray().Any(static preset => StyleMerge.Get(preset, "npDesignSize")?.ValueKind == JsonValueKind.True))
        {
            return settings;
        }

        var effective = JsonObject.Create(root)!;
        var presets = effective["typography"]!["fontSizes"]!.AsArray();
        var range = ReadRange(root);
        foreach (var preset in presets.OfType<JsonObject>())
        {
            if (preset["npDesignSize"] is not JsonValue marker || !marker.TryGetValue<bool>(out var managed) || !managed ||
                String(preset["size"]) is not { } raw || !TryMetric(raw, out var size, out var unit))
            {
                continue;
            }
            preset["value"] = CssValue(preset["fluid"], size, unit, range);
        }
        return JsonSerializer.SerializeToElement(effective, JsonNodeContext.Default.JsonObject);
    }

    internal static ThemeFluidTypography? AuthorRange(JsonElement? settings)
    {
        var fluid = StyleMerge.Get(settings, "typography.fluid");
        if (fluid?.ValueKind != JsonValueKind.True &&
            (fluid is not { ValueKind: JsonValueKind.Object } value || !value.EnumerateObject().Any()))
        {
            return null;
        }
        var range = ReadRange(settings);
        return range.MaxViewport > range.MinViewport ? range : null;
    }

    internal static string AuthorValue(string raw, ThemeFluidTypography? range)
        => range is not null && TryMetric(raw, out var size, out var unit) &&
            unit is "px" or "em" or "rem" && size * (unit == "px" ? 1 : 16) > range.MinFontSize
            ? CssValue(JsonValue.Create(true), size, unit, range) : raw;

    private static ThemeFluidTypography ReadRange(JsonElement? settings)
    {
        var fluid = StyleMerge.Get(settings, "typography.fluid");
        return new()
        {
            MinViewport = Pixels(Text(StyleMerge.Get(fluid, "minViewportWidth"))) ?? 320,
            MaxViewport = Pixels(Text(StyleMerge.Get(fluid, "maxViewportWidth"))) ??
                Pixels(Text(StyleMerge.Get(settings, "layout.wideSize"))) ?? 1600,
            MinFontSize = Pixels(Text(StyleMerge.Get(fluid, "minFontSize"))) ?? 14,
        };
    }

    private static string CssValue(JsonNode? fluid, double preferred, string unit, ThemeFluidTypography range)
    {
        var minViewport = range.MinViewport;
        var maxViewport = range.MaxViewport;
        var minimum = range.MinFontSize;
        var value = preferred.ToString("0.####", CultureInfo.InvariantCulture) + unit;
        if (unit is "vw" or "vh" || maxViewport <= minViewport)
            return value;
        var unitScale = unit == "px" ? 1 : 16;
        double lowPixels;
        double highPixels;
        string low;
        string high;
        if (fluid is JsonObject bounds)
        {
            if (String(bounds["min"]) is not { } min || String(bounds["max"]) is not { } max ||
                Pixels(min) is not { } lower || Pixels(max) is not { } upper || upper < lower)
            {
                return value;
            }
            lowPixels = lower;
            highPixels = upper;
            low = min;
            high = max;
        }
        else
        {
            highPixels = preferred * unitScale;
            if (fluid is not JsonValue flag || !flag.TryGetValue<bool>(out var enabled) || !enabled || highPixels <= minimum)
                return value;
            // 随字号增大降低最小字号比例，并以主题声明的最小字号为下限。
            var ratio = Math.Clamp(1 - 0.075 * Math.Log2(highPixels), 0.25, 0.75);
            var lower = Math.Max(minimum / unitScale, Round(preferred * ratio));
            lowPixels = lower * unitScale;
            low = Metric(lower, unit);
            high = value;
        }
        if (highPixels == lowPixels)
            return low;
        var slope = 100 * (highPixels - lowPixels) / (maxViewport - minViewport);
        var baseline = Metric(lowPixels / 16, "rem");
        var offset = Metric(minViewport / (100 * unitScale), unit);
        return $"clamp({low}, {baseline} + ((1vw - {offset}) * {Round(slope).ToString("0.###", CultureInfo.InvariantCulture)}), {high})";
    }

    private static double? Pixels(string? raw)
    {
        if (raw is null || !TryMetric(raw, out var number, out var unit))
            return null;
        return unit switch { "px" => number, "rem" or "em" => number * 16, _ => null };
    }

    private static bool TryMetric(string raw, out double value, out string unit)
    {
        var digits = 0;
        while (digits < raw.Length && (char.IsAsciiDigit(raw[digits]) || raw[digits] == '.'))
            digits++;
        unit = raw[digits..];
        value = 0;
        return unit is "px" or "rem" or "em" or "vw" or "vh" &&
            double.TryParse(raw.AsSpan(0, digits), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) &&
            value is > 0 and <= 100000;
    }

    private static string? String(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string? Text(JsonElement? node) =>
        node is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static double Round(double value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);

    private static string Metric(double value, string unit) =>
        Round(value).ToString("0.###", CultureInfo.InvariantCulture) + unit;
}
