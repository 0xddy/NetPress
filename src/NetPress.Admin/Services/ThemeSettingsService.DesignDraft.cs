using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using NetPress.Blocks;
using NetPress.Media;
using NetPress.Themes;

namespace NetPress.Admin.Services;

public sealed partial class ThemeSettingsService
{
    internal const string DesignVersionField = "designVersion";
    internal const string DesignRevisionField = "styleRevision";
    internal const int DefaultStyleRevision = -1;
    internal const string PreviewRevisionField = "stylePreviewRevision";
    internal const string BlockPatchField = "styleBlockPatch";
    internal const string BackgroundPatchField = "styleBackgroundPatch";
    internal const string ShadowPresetsField = "styleShadowPresets";
    internal const string ElementColorPatchField = "styleElementColorPatch";
    internal const string PalettePatchField = "stylePalettePatch";
    internal const string ResetStyleField = "styleReset";

    private static readonly string[] BackgroundProperties = ["backgroundSize", "backgroundPosition", "backgroundRepeat", "backgroundAttachment"];

    internal async Task<ThemeSettings?> DesignDraftAsync(ThemeSettingsModel model, IFormCollection form, AdminFieldFormResult read, bool previewing, CancellationToken cancellationToken)
    {
        var options = Options(model.Declarations, read.Values);
        var previewRevision = previewing ? form[PreviewRevisionField].ToString() : "";
        var revision = previewRevision.Length > 0 ? previewRevision : form[DesignRevisionField].ToString();
        var reset = form[ResetStyleField].ToString();
        if (reset is not ("" or "1") || (reset == "1" && previewRevision.Length == 0 && revision.Length > 0))
            return null;
        if (revision.Length > 0)
        {
            if (!int.TryParse(revision, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ||
                services.GetService(typeof(IThemeStyleHistory)) is not IThemeStyleHistory history)
            {
                return null;
            }
            var timeline = model.Timeline ?? await history.ListAsync(model.Theme.Id, cancellationToken);
            var selected = timeline.Revisions.FirstOrDefault(item => item.Version == id);
            if (selected is null && id != DefaultStyleRevision)
                return null;
            var restored = model.Stored with { Variation = selected?.Variation, Styles = selected?.Styles, Options = options };
            if (previewRevision.Length > 0)
                return restored;
            model = model with { Stored = restored };
        }

        if (reset == "1")
            model = model with { Stored = model.Stored with { Variation = null, Styles = null } };

        var validCss = BlockCss.IsValidStylesheetText(form[CssField].ToString());
        if (!validCss && !previewing)
            return null;

        try
        {
            var variation = form[VariationField].ToString();
            if (form[StylePresetPatchField].ToString() is { Length: > 0 } selection)
            {
                if (JsonSerializer.Deserialize(selection, ThemeDesignDraftJsonContext.Default.BackgroundPatch) is not { } presets ||
                    ApplyPresetSelection(model, presets, variation) is not { } selected)
                {
                    return null;
                }
                model = model with { Stored = selected };
            }
            else if (!form.ContainsKey(StylePresetPatchField) && !string.Equals(variation, model.Stored.Variation ?? "", StringComparison.Ordinal))
            {
                model = model with { Stored = model.Stored with { Styles = ClearPresetSelection(model.Stored.Styles) } };
            }
            var draft = model.Stored with
            {
                Options = options,
                Variation = variation,
                Styles = ParseStyles(model, form, keepExplicitDefaults: true, includeCss: validCss),
            };
            if (form[BlockPatchField].ToString() is { Length: > 0 } blockJson)
            {
                var changes = JsonSerializer.Deserialize(blockJson, ThemeDesignDraftJsonContext.Default.BlockPatch);
                if (previewing && changes is not null)
                    OmitInvalidDraftCss(changes);
                if (changes is null || services.GetService(typeof(IBlockGlobalStyleDrafts)) is not IBlockGlobalStyleDrafts blocks ||
                    blocks.Apply(draft, changes) is not { } blockDraft)
                {
                    return null;
                }
                draft = blockDraft;
            }

            var background = form[BackgroundPatchField].ToString();
            var shadowPresets = form[ShadowPresetsField].ToString();
            var colors = form[ElementColorPatchField].ToString();
            var palette = form[PalettePatchField].ToString();
            var fonts = form[FontPatchField].ToString();
            var typography = form[TypographyPatchField].ToString();
            var fontSizes = form[FontSizePresetsField].ToString();
            var layout = form[LayoutPatchField].ToString();
            if (background.Length == 0 && shadowPresets.Length == 0 && colors.Length == 0 && palette.Length == 0 &&
                fonts.Length == 0 && typography.Length == 0 && fontSizes.Length == 0 && layout.Length == 0)
            {
                return draft;
            }

            var root = draft.Styles is { ValueKind: JsonValueKind.Object } styles
                ? JsonNode.Parse(styles.GetRawText())!.AsObject() : new JsonObject();
            if (background.Length > 0)
            {
                var changes = JsonSerializer.Deserialize(background, ThemeDesignDraftJsonContext.Default.BackgroundPatch);
                if (changes is null || !await ApplyBackgroundAsync(root, changes, cancellationToken))
                    return null;
            }
            if (shadowPresets.Length > 0 && !ApplyShadows(root, shadowPresets))
                return null;
            if (colors.Length > 0 && !ApplyElementColors(root, colors))
                return null;
            if (palette.Length > 0 && !ApplyPalette(root, palette))
                return null;
            if (fonts.Length > 0 && !ApplyFontChoices(root, model, draft.Variation, fonts))
                return null;
            if (fontSizes.Length > 0 && !ApplySizePresets(root, model, fontSizes))
                return null;
            if (typography.Length > 0 && !ApplyTypography(root, model, typography))
                return null;
            if (layout.Length > 0 && (JsonSerializer.Deserialize(layout, ThemeDesignDraftJsonContext.Default.BackgroundPatch) is not { } changedLayout ||
                !ApplyLayout(root, changedLayout)))
            {
                return null;
            }
            return draft with { Styles = root.Count == 0 ? null : JsonSerializer.Deserialize(root.ToJsonString(), ThemeSettingsJsonContext.Default.JsonElement) };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void OmitInvalidDraftCss(Dictionary<string, Dictionary<string, string>> blocks)
    {
        foreach (var (block, changes) in blocks.ToArray())
        {
            if (changes is null)
                continue;
            foreach (var name in changes.Keys.Where(static key => key == "css" || key.EndsWith(".css", StringComparison.Ordinal)).ToArray())
            {
                var value = changes[name];
                if (value is not null && (value.Length > 8192 || !BlockCss.IsValidStylesheetText(value)))
                    changes.Remove(name);
            }
            if (changes.Count == 0)
                blocks.Remove(block);
        }
    }

    private async Task<bool> ApplyBackgroundAsync(JsonObject root, Dictionary<string, string> changes, CancellationToken cancellationToken)
    {
        var style = GetSection(root, "styles");
        foreach (var (name, value) in changes)
        {
            if (value is null)
                return false;
            switch (name)
            {
                case "color" when ValidColor("background", value):
                    SetProperty(style, "color", "background", value.Length == 0 ? null : value);
                    break;
                case "gradient" when ValidColor("gradient", value):
                    SetBackgroundGradient(style, value.Length == 0 ? null : value);
                    break;
                case "media" when value == "":
                    style.Remove("backgroundImage");
                    break;
                case "media" when long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0:
                    if (services.GetService(typeof(IMediaLibrary)) is not IMediaLibrary media ||
                        await media.GetAsync(id, cancellationToken) is not { IsImage: true } image)
                    {
                        return false;
                    }
                    var descriptor = new JsonObject { ["url"] = image.Url, ["id"] = image.Id, ["source"] = "media", ["title"] = image.Title };
                    if (BlockBackground.Read("backgroundImage", JsonSerializer.Deserialize(descriptor.ToJsonString(), ThemeSettingsJsonContext.Default.JsonElement)) is null)
                        return false;
                    style["backgroundImage"] = descriptor;
                    break;
                default:
                    if (!BackgroundProperties.Contains(name, StringComparer.Ordinal))
                        return false;
                    if (value == "")
                        style.Remove(name);
                    else if (BlockBackground.Read(name, JsonSerializer.SerializeToElement(value, ThemeDesignDraftJsonContext.Default.String)) is { } validated)
                        style[name] = validated;
                    else
                        return false;
                    break;
            }
        }
        if (style.Count == 0)
            root.Remove("styles");
        return true;
    }

    private static bool ApplyShadows(JsonObject root, string json)
    {
        var values = JsonSerializer.Deserialize(json, ThemeDesignDraftJsonContext.Default.Shadows);
        if (values is not { Length: <= 30 })
            return false;
        var slugs = new HashSet<string>(StringComparer.Ordinal);
        var presets = new JsonArray();
        foreach (var item in values)
        {
            if (item is null || item.Slug is not { Length: > 0 and <= 64 } slug || !char.IsAsciiLetterOrDigit(slug[0]) ||
                !slug.All(static c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') || !slugs.Add(slug) ||
                item.Name is not { Length: > 0 and <= 100 } label || string.IsNullOrWhiteSpace(label) ||
                BlockShadow.Css(item.Value) is not { } css)
            {
                return false;
            }
            presets.Add(new JsonObject { ["slug"] = slug, ["name"] = label.Trim(), ["value"] = css });
        }

        var settingsNode = GetSection(root, "settings");
        var shadow = GetSection(settingsNode, "shadow");
        if (presets.Count > 0)
            shadow["presets"] = presets;
        else
            shadow.Remove("presets");
        if (shadow.Count == 0)
            settingsNode.Remove("shadow");
        if (settingsNode.Count == 0)
            root.Remove("settings");
        return true;
    }
}

internal sealed class ThemeDesignShadow
{
    public string? Slug { get; set; }
    public string? Name { get; set; }
    public string? Value { get; set; }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(Dictionary<string, string>), TypeInfoPropertyName = "BackgroundPatch")]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, string>>), TypeInfoPropertyName = "BlockPatch")]
[JsonSerializable(typeof(ThemeDesignShadow[]), TypeInfoPropertyName = "Shadows")]
[JsonSerializable(typeof(ThemeDesignPalettePatch))]
[JsonSerializable(typeof(ThemeDesignSizePatch))]
internal sealed partial class ThemeDesignDraftJsonContext : JsonSerializerContext;
