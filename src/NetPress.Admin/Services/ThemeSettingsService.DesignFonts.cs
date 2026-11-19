using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Themes;

namespace NetPress.Admin.Services;

public sealed partial class ThemeSettingsService
{
    internal const string FontPatchField = "styleFontPatch";
    private const string InstalledFaces = "npInstalledFaces";
    private const string DisabledThemeFonts = "disabledFontFamilies";

    internal async Task<(ThemeFontActivationResult? Result, bool Stale)> ActivateFontsAsync(
        string theme, int version, ThemeFontActivation activation, ThemeFontLibrary library, CancellationToken cancellationToken)
    {
        if (services.GetService(typeof(IThemeStyleHistory)) is not IThemeStyleHistory history ||
            await LoadPreviewAsync(theme, cancellationToken) is not { } model)
        {
            return (null, false);
        }

        var timeline = await history.ListAsync(theme, cancellationToken);
        if (timeline.Version != version)
            return (null, true);
        var root = StyleRoot(timeline.Settings.Styles);
        if (!ApplyFontActivation(root, model, activation, await library.ListAsync(cancellationToken)))
            return (null, false);
        var updated = root.Count == 0 ? (JsonElement?)null : JsonSerializer.Deserialize(root.ToJsonString(), ThemeSettingsJsonContext.Default.JsonElement);
        if (SameStyles(timeline.Settings.Styles, updated))
            return (new ThemeFontActivationResult { Version = version, Styles = updated }, false);

        var saved = await history.SaveAsync(theme, timeline.Settings with { Styles = updated }, version, cancellationToken);
        if (saved is null)
            return (null, true);
        if (saved.Settings is not { } normalized)
            return (null, false);

        var current = await history.ListAsync(theme, cancellationToken);
        return current.Version == version + 1 && SameStyles(current.Settings.Styles, normalized.Styles)
            ? (new ThemeFontActivationResult { Version = current.Version, Styles = current.Settings.Styles }, false)
            : (null, true);
    }

    private static JsonObject StyleRoot(JsonElement? styles) =>
        styles is { ValueKind: JsonValueKind.Object } value ? JsonNode.Parse(value.GetRawText())!.AsObject() : new JsonObject();

    private static bool SameStyles(JsonElement? left, JsonElement? right) =>
        left is { } a && right is { } b ? JsonElement.DeepEquals(a, b) : left is null && right is null;

    private static HashSet<string> ThemeFamilySlugs(ThemeSettingsModel model) =>
        model.Tokens.SelectMany(static group => group.Tokens).Where(static token => token.Name.StartsWith("token.fontFamily.", StringComparison.Ordinal))
            .Select(static token => token.Name["token.fontFamily.".Length..]).ToHashSet(StringComparer.Ordinal);

    private static bool ApplyFontActivation(JsonObject root, ThemeSettingsModel model, ThemeFontActivation activation, ThemeFontFace[] installed)
    {
        if (activation.Active is not { Length: <= 100 } active || activation.Disabled is not { Length: <= 100 } disabled)
            return false;
        var activeIds = active.ToHashSet();
        var themeFamilies = ThemeFamilySlugs(model);
        if (activeIds.Count != active.Length || active.Any(id => !installed.Any(face => face.Id == id)) ||
            disabled.Distinct(StringComparer.Ordinal).Count() != disabled.Length || disabled.Any(slug => !themeFamilies.Contains(slug)))
        {
            return false;
        }

        var settingsNode = GetSection(root, "settings");
        var typography = GetSection(settingsNode, "typography");
        var fonts = new JsonArray();
        if (typography["fontFamilies"] is JsonArray previous)
        {
            foreach (var item in previous)
            {
                if (item is not JsonObject record || record[InstalledFaces] is null)
                    fonts.Add(item?.DeepClone());
            }
        }
        foreach (var family in installed.Where(face => activeIds.Contains(face.Id)).GroupBy(static face => face.Slug))
        {
            var faces = new JsonArray();
            foreach (var face in family)
            {
                faces.Add(new JsonObject
                {
                    ["id"] = face.Id.ToString("N"),
                    ["style"] = face.Style,
                    ["weight"] = face.Weight,
                    ["maxWeight"] = face.MaxWeight,
                });
            }
            fonts.Add(new JsonObject
            {
                ["name"] = family.First().Family,
                ["slug"] = family.Key,
                ["value"] = family.Key,
                [InstalledFaces] = faces,
            });
        }
        if (fonts.Count > 0)
            typography["fontFamilies"] = fonts;
        else
            typography.Remove("fontFamilies");
        if (disabled.Length > 0)
            typography[DisabledThemeFonts] = new JsonArray([.. disabled.Select(static value => JsonValue.Create(value))]);
        else
            typography.Remove(DisabledThemeFonts);
        if (typography.Count == 0)
            settingsNode.Remove("typography");
        if (settingsNode.Count == 0)
            root.Remove("settings");
        return true;
    }

    private bool ApplyFontChoices(JsonObject root, ThemeSettingsModel model, string? variation, string json)
    {
        if (JsonSerializer.Deserialize(json, ThemeDesignDraftJsonContext.Default.BackgroundPatch) is not { Count: <= 11 } assignments)
            return false;
        var families = ThemeFamilySlugs(model);
        var presetId = root["presetVariations"] is JsonObject presets && presets["typography"] is JsonValue selection &&
            selection.TryGetValue<string>(out var chosen) ? chosen : variation;
        if (!string.IsNullOrEmpty(presetId) && settings.Variations(model.Theme.Id).FirstOrDefault(preset => preset.Id == presetId)?.Settings is
            { ValueKind: JsonValueKind.Object } selected && selected.TryGetProperty("typography", out var type) &&
            type.ValueKind == JsonValueKind.Object && type.TryGetProperty("fontFamilies", out var available) && available.ValueKind == JsonValueKind.Array)
        {
            foreach (var family in available.EnumerateArray())
            {
                if (family.ValueKind == JsonValueKind.Object && family.TryGetProperty("slug", out var slug) && slug.ValueKind == JsonValueKind.String)
                    families.Add(slug.GetString()!);
            }
        }
        if (root["settings"] is JsonObject settingsNode && settingsNode["typography"] is JsonObject typography)
        {
            if (typography["fontFamilies"] is JsonArray installed)
            {
                foreach (var item in installed.OfType<JsonObject>())
                {
                    if (item[InstalledFaces] is JsonArray { Count: > 0 } && item["slug"] is JsonValue slug && slug.TryGetValue<string>(out var id))
                        families.Add(id);
                }
            }
            if (typography[DisabledThemeFonts] is JsonArray disabled)
            {
                foreach (var item in disabled.OfType<JsonValue>())
                {
                    if (item.TryGetValue<string>(out var id))
                        families.Remove(id);
                }
            }
        }

        foreach (var (target, family) in assignments)
        {
            if (family is null || family.Length > 0 && !families.Contains(family) ||
                target is not ("text" or "link" or "caption" or "button" or "heading" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6"))
            {
                return false;
            }
            var styles = GetSection(root, "styles");
            var container = target == "text" ? styles : GetSection(GetSection(styles, "elements"), target);
            // 原有主题支持平级的元素属性，清理同名覆盖，避免掩盖新的嵌套排版。
            container.Remove("fontFamily");
            SetProperty(container, "typography", "fontFamily", family.Length == 0 ? null : "var:preset|font-family|" + family);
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

}

internal sealed class ThemeFontActivation
{
    public Guid[]? Active { get; set; }
    public string[]? Disabled { get; set; }
}

internal sealed class ThemeFontActivationResult
{
    public int Version { get; set; }
    public JsonElement? Styles { get; set; }
}
