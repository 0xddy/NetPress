using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Admin.Services;

public sealed partial class ThemeSettingsService
{
    internal const string CustomPalettePrefix = "np-custom-";

    private static bool ApplyElementColors(JsonObject root, string json)
    {
        if (JsonSerializer.Deserialize(json, ThemeDesignDraftJsonContext.Default.BlockPatch) is not { Count: <= 12 } changes)
            return false;

        var styles = GetSection(root, "styles");
        var elements = GetSection(styles, "elements");
        foreach (var (name, fields) in changes)
        {
            if (name is not ("text" or "background" or "link" or "caption" or "button" or "heading" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6") ||
                fields is not { Count: <= 3 })
            {
                return false;
            }

            if (name is "text" or "background")
            {
                foreach (var (field, value) in fields)
                {
                    if (value is null || !SupportsColor(name, field) || !ValidColor(field, value))
                        return false;
                    var color = value.Length == 0 ? null : value;
                    if (name == "background" && field == "gradient")
                        SetBackgroundGradient(styles, color);
                    else
                        SetProperty(styles, "color", field, color);
                }
                continue;
            }

            var element = GetSection(elements, name);
            foreach (var (field, value) in fields)
            {
                if (value is null || !SupportsColor(name, field) || !ValidColor(field, value))
                    return false;

                var text = value.Length == 0 ? null : value;
                if (field == "hoverText")
                {
                    var hover = GetSection(element, ":hover");
                    SetProperty(hover, "color", "text", text);
                    if (hover.Count == 0)
                        element.Remove(":hover");
                }
                else
                {
                    if (element["color"] is JsonObject)
                    {
                        SetProperty(element, "color", field, text);
                    }
                    else
                    {
                        var key = field == "text" ? "color" : field;
                        if (text is null)
                            element.Remove(key);
                        else
                            element[key] = text;
                    }
                }
            }
            if (element.Count == 0)
                elements.Remove(name);
        }
        if (elements.Count == 0)
            styles.Remove("elements");
        if (styles.Count == 0)
            root.Remove("styles");
        return true;
    }

    private static void SetBackgroundGradient(JsonObject styles, string? value)
    {
        SetProperty(styles, "color", "gradient", null);
        SetProperty(styles, "background", "gradient", value);
    }

    private static bool SupportsColor(string element, string field) => field switch
    {
        "text" => element != "background",
        "hoverText" => element == "link",
        "background" or "gradient" => element is not ("text" or "link" or "caption"),
        _ => false,
    };

    private static bool ValidColor(string field, string value)
    {
        if (value.Length == 0)
            return true;
        var gradient = field == "gradient";
        var preset = gradient ? "var:preset|gradient|" : "var:preset|color|";
        if (value.StartsWith(preset, StringComparison.Ordinal))
            return ValidSlug(value[preset.Length..]);
        return gradient ? BlockGradient.IsValid(value) : BlockBorder.Color(value) == value;
    }

    private static bool ApplyPalette(JsonObject root, string json)
    {
        var patch = JsonSerializer.Deserialize(json, ThemeDesignDraftJsonContext.Default.ThemeDesignPalettePatch);
        if (patch is null || patch.Colors is null && patch.Gradients is null)
            return false;

        var settings = GetSection(root, "settings");
        var color = GetSection(settings, "color");
        if (patch.Colors is not null && !ReplaceCustomPresets(color, "palette", patch.Colors, gradient: false) ||
            patch.Gradients is not null && !ReplaceCustomPresets(color, "gradients", patch.Gradients, gradient: true))
        {
            return false;
        }
        if (color.Count == 0)
            settings.Remove("color");
        if (settings.Count == 0)
            root.Remove("settings");
        return true;
    }

    private static bool ReplaceCustomPresets(JsonObject color, string property, ThemeDesignPreset[] values, bool gradient)
    {
        if (values.Length > 50)
            return false;
        var next = color[property] is JsonArray prior
            ? new JsonArray([.. prior.Where(static item => item is not JsonObject preset || preset["npCustom"] is not JsonValue flag ||
                !flag.TryGetValue<bool>(out var custom) || !custom).Select(static item => item?.DeepClone())])
            : new JsonArray();
        var slugs = next.OfType<JsonObject>().Select(static preset => preset["slug"] is JsonValue key && key.TryGetValue<string>(out var slug) ? slug : null)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var item in values)
        {
            if (item is not { Slug: { } slug, Name: { } label, Value: { } value } || !slug.StartsWith(CustomPalettePrefix, StringComparison.Ordinal) ||
                !ValidSlug(slug) || !slugs.Add(slug) || label.Trim().Length is 0 or > 100 || value.Length == 0 ||
                (gradient ? !BlockGradient.IsValid(value) : BlockBorder.Color(value) != value))
            {
                return false;
            }
            next.Add(new JsonObject { ["slug"] = slug, ["name"] = label.Trim(), ["value"] = value, ["npCustom"] = true });
        }
        if (next.Count == 0)
            color.Remove(property);
        else
            color[property] = next;
        return true;
    }

    private static bool ValidSlug(string slug) => slug.Length is > 0 and <= 64 && char.IsAsciiLetterOrDigit(slug[0]) &&
        slug.All(static c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
}

internal sealed class ThemeDesignPalettePatch
{
    public ThemeDesignPreset[]? Colors { get; set; }
    public ThemeDesignPreset[]? Gradients { get; set; }
}

internal sealed class ThemeDesignPreset
{
    public string? Slug { get; set; }
    public string? Name { get; set; }
    public string? Value { get; set; }
}
