using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NetPress.Admin.Services;

public sealed partial class ThemeSettingsService
{
    internal const string TypographyPatchField = "styleTypographyPatch";
    internal const string FontSizePresetsField = "styleFontSizePresets";
    internal const string CustomSizePrefix = "np-size-";

    private static HashSet<string> ThemeSizeSlugs(ThemeSettingsModel model) =>
        model.Tokens.SelectMany(static group => group.Tokens).Where(static token => token.Name.StartsWith("token.fontSize.", StringComparison.Ordinal))
            .Select(static token => token.Name["token.fontSize.".Length..]).ToHashSet(StringComparer.Ordinal);

    private static bool ApplyTypography(JsonObject root, ThemeSettingsModel model, string json)
    {
        if (JsonSerializer.Deserialize(json, ThemeDesignDraftJsonContext.Default.BlockPatch) is not { Count: <= 11 } targets)
            return false;

        var sizes = ThemeSizeSlugs(model);
        if (root["settings"] is JsonObject settings && settings["typography"] is JsonObject typography && typography["fontSizes"] is JsonArray presets)
        {
            foreach (var preset in presets.OfType<JsonObject>())
            {
                if (preset["slug"] is JsonValue slug && slug.TryGetValue<string>(out var name))
                    sizes.Add(name);
            }
        }

        foreach (var (target, values) in targets)
        {
            if (target is not ("text" or "link" or "heading" or "caption" or "button" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6") ||
                values is not { Count: <= 8 })
            {
                return false;
            }
            var styles = GetSection(root, "styles");
            var container = target == "text" ? styles : GetSection(GetSection(styles, "elements"), target);
            foreach (var (property, value) in values)
            {
                if (value is null || !SupportsTypography(target, property) || !ValidTypography(property, value, sizes))
                    return false;
                container.Remove(property);
                SetProperty(container, "typography", property, value.Length == 0 ? null : value);
            }
            if (target != "text" && styles["elements"] is JsonObject elements)
            {
                if (container.Count == 0)
                    elements.Remove(target);
                if (elements.Count == 0)
                    styles.Remove("elements");
            }
            if (styles.Count == 0)
                root.Remove("styles");
        }
        return true;
    }

    private static bool SupportsTypography(string target, string property) => property switch
    {
        "fontSize" => target != "heading",
        "fontWeight" or "fontStyle" or "lineHeight" or "textAlign" => true,
        "letterSpacing" or "textTransform" => target != "link",
        "textDecoration" => target == "link",
        _ => false,
    };

    private static bool ValidTypography(string property, string value, HashSet<string> sizes)
    {
        if (value.Length == 0)
            return true;
        const string preset = "var:preset|font-size|";
        return property switch
        {
            "fontSize" => value.StartsWith(preset, StringComparison.Ordinal) ? sizes.Contains(value[preset.Length..]) : ValidSize(value),
            "fontWeight" => value is "100" or "200" or "300" or "400" or "500" or "600" or "700" or "800" or "900",
            "fontStyle" => value is "normal" or "italic" or "oblique",
            "lineHeight" => DesignNumber().IsMatch(value) && DecimalValue(value) is >= 0.1m and <= 20,
            "letterSpacing" => TrySize(value, out var amount, out _) && amount is >= -1000 and <= 1000,
            "textAlign" => value is "left" or "center" or "right" or "justify",
            "textTransform" => value is "none" or "uppercase" or "lowercase" or "capitalize",
            "textDecoration" => value is "none" or "underline" or "line-through",
            _ => false,
        };
    }

    private static bool ApplySizePresets(JsonObject root, ThemeSettingsModel model, string json)
    {
        var patch = JsonSerializer.Deserialize(json, ThemeDesignDraftJsonContext.Default.ThemeDesignSizePatch);
        if (patch is null || patch.Theme is null && patch.Custom is null || patch.Theme is { Count: > 50 } || patch.Custom is { Length: > 50 })
            return false;
        var settings = GetSection(root, "settings");
        var typography = GetSection(settings, "typography");
        var presets = typography["fontSizes"] as JsonArray;
        if (presets is null)
        {
            presets = [];
            typography["fontSizes"] = presets;
        }

        if (patch.Theme is not null)
        {
            var known = ThemeSizeSlugs(model);
            foreach (var (slug, definition) in patch.Theme)
            {
                if (!known.Contains(slug) || definition is not null && !ValidSizePreset(definition))
                    return false;
                RemoveSize(presets, slug);
                if (definition is not null)
                    presets.Add(SizeRecord(definition, slug, null));
            }
        }

        if (patch.Custom is not null)
        {
            for (var index = presets.Count - 1; index >= 0; index--)
            {
                if (presets[index] is JsonObject item && SizeSlug(item)?.StartsWith(CustomSizePrefix, StringComparison.Ordinal) == true)
                    presets.RemoveAt(index);
            }
            var slugs = presets.OfType<JsonObject>().Select(SizeSlug).OfType<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var item in patch.Custom)
            {
                if (item is not { Slug: { } slug, Name: { } label } || !slug.StartsWith(CustomSizePrefix, StringComparison.Ordinal) ||
                    !ValidSlug(slug) || !slugs.Add(slug) || label.Trim().Length is 0 or > 100 || !ValidSizePreset(item))
                {
                    return false;
                }
                presets.Add(SizeRecord(item, slug, label.Trim()));
            }
        }
        if (presets.Count == 0)
            typography.Remove("fontSizes");
        if (typography.Count == 0)
            settings.Remove("typography");
        if (settings.Count == 0)
            root.Remove("settings");
        return true;
    }

    private static void RemoveSize(JsonArray presets, string slug)
    {
        for (var index = presets.Count - 1; index >= 0; index--)
        {
            if (presets[index] is JsonObject item && SizeSlug(item) == slug)
                presets.RemoveAt(index);
        }
    }

    private static string? SizeSlug(JsonObject item) =>
        item["slug"] is JsonValue value && value.TryGetValue<string>(out var slug) ? slug : null;

    private static JsonObject SizeRecord(ThemeDesignSize item, string slug, string? label)
    {
        var size = new JsonObject { ["slug"] = slug, ["size"] = item.Size, ["npDesignSize"] = true };
        if (label is not null)
            size["name"] = label;
        size["fluid"] = item.Mode switch
        {
            "auto" => JsonValue.Create(true),
            "bounded" => new JsonObject { ["min"] = item.Min, ["max"] = item.Max },
            _ => JsonValue.Create(false),
        };
        return size;
    }

    private static bool ValidSizePreset(ThemeDesignSize item)
    {
        if (item.Size is not { } size || !ValidSize(size))
            return false;
        return item.Mode switch
        {
            "fixed" or "auto" => string.IsNullOrEmpty(item.Min) && string.IsNullOrEmpty(item.Max),
            "bounded" => AbsoluteSize(size) is not null && AbsoluteSize(item.Min) is { } min &&
                AbsoluteSize(item.Max) is { } max && max >= min,
            _ => false,
        };
    }

    private static bool ValidSize(string value) => TrySize(value, out var number, out var unit) &&
        number is >= 0.1m and <= 1000 && unit != "%";

    private static decimal? AbsoluteSize(string? value)
    {
        if (value is null || !TrySize(value, out var number, out var unit) || number is < 0.1m or > 1000)
            return null;
        return unit switch { "px" => number, "em" or "rem" => number * 16, _ => null };
    }

    private static bool TrySize(string value, out decimal amount, out string unit)
    {
        var match = DesignLength().Match(value);
        amount = match.Success ? DecimalValue(match.Groups["amount"].Value) : 0;
        unit = match.Groups["unit"].Value;
        return match.Success;
    }

    private static decimal DecimalValue(string value) =>
        decimal.Parse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\A-?(?:[0-9]{1,4}(?:\.[0-9]{1,4})?|\.[0-9]{1,4})\z", RegexOptions.CultureInvariant)]
    private static partial Regex DesignNumber();

    [GeneratedRegex(@"\A(?<amount>-?(?:[0-9]{1,4}(?:\.[0-9]{1,4})?|\.[0-9]{1,4}))(?<unit>rem|em|px|vw|vh|%)\z", RegexOptions.CultureInvariant)]
    private static partial Regex DesignLength();
}

internal sealed class ThemeDesignSizePatch
{
    public Dictionary<string, ThemeDesignSize?>? Theme { get; set; }
    public ThemeDesignSize[]? Custom { get; set; }
}

internal sealed class ThemeDesignSize
{
    public string? Slug { get; set; }
    public string? Name { get; set; }
    public string? Size { get; set; }
    public string? Mode { get; set; }
    public string? Min { get; set; }
    public string? Max { get; set; }
}
