using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Themes;

namespace NetPress.Admin.Services;

public sealed partial class ThemeSettingsService
{
    internal const string StylePresetPatchField = "stylePresetPatch";

    private static ThemeSettings? ApplyPresetSelection(ThemeSettingsModel model, Dictionary<string, string> choices, string fullVariation)
    {
        if (choices.Count > 3 || choices.Keys.Any(key => key is not ("full" or "color" or "typography")))
            return null;
        var root = model.Stored.Styles is { ValueKind: JsonValueKind.Object } source ? JsonObject.Create(source)! : new JsonObject();
        if (choices.TryGetValue("full", out var full))
        {
            if (full != "1" || fullVariation.StartsWith("colors-", StringComparison.Ordinal) ||
                fullVariation.StartsWith("typography-", StringComparison.Ordinal) || !model.Variations.Any(option => option.Id == fullVariation))
            {
                return null;
            }
            var custom = root["styles"] is JsonObject styles ? OnlyCustomCss(styles) : new JsonObject();
            root.Clear();
            if (custom.Count > 0)
                root["styles"] = custom;
        }

        foreach (var (group, prefix) in new[] { ("color", "colors-"), ("typography", "typography-") })
        {
            if (!choices.TryGetValue(group, out var id))
                continue;
            if (id is null || id.Length > 0 && (!id.StartsWith(prefix, StringComparison.Ordinal) ||
                !model.Variations.Any(option => option.Id == id)))
            {
                return null;
            }
            foreach (var section in new[] { "settings", "styles" })
            {
                if (ToElement(root[section]) is { } current)
                {
                    var updated = ThemePresetLayers.Replace(current, null, group, settings: section == "settings");
                    if (updated is { } value)
                        root[section] = JsonNode.Parse(value.GetRawText());
                    else
                        root.Remove(section);
                }
            }
            GetSection(root, "presetVariations")[group] = id;
        }
        return model.Stored with { Styles = ToElement(root) };
    }

    private static JsonObject OnlyCustomCss(JsonObject root)
    {
        var custom = new JsonObject();
        if (root["css"] is JsonValue css)
            custom["css"] = css.DeepClone();
        if (root["blocks"] is JsonObject blocks)
        {
            var scoped = new JsonObject();
            foreach (var (name, style) in blocks)
            {
                if (style is JsonObject block && CopyBlockCss(block) is { Count: > 0 } value)
                    scoped[name] = value;
            }
            if (scoped.Count > 0)
                custom["blocks"] = scoped;
        }
        return custom;
    }

    private static JsonObject CopyBlockCss(JsonObject source)
    {
        var styles = new JsonObject();
        foreach (var (name, value) in source)
        {
            if (name == "css" && value is JsonValue css)
                styles[name] = css.DeepClone();
            else if (value is JsonObject block && CopyBlockCss(block) is { Count: > 0 } child)
                styles[name] = child;
        }
        return styles;
    }

    private static JsonElement? ToElement(JsonNode? value)
    {
        if (value is null || value is JsonObject { Count: 0 })
            return null;
        return JsonSerializer.Deserialize(value.ToJsonString(), ThemeSettingsJsonContext.Default.JsonElement);
    }

    private static JsonElement? ClearPresetSelection(JsonElement? styles)
    {
        if (styles is not { ValueKind: JsonValueKind.Object } source)
            return styles;
        var root = JsonObject.Create(source)!;
        root.Remove("presetVariations");
        return ToElement(root);
    }
}
