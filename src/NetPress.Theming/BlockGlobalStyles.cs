using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NetPress.Blocks;
using NetPress.Data.Entities;
using NetPress.Themes;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary>只合并确认过的区块样式，保留当前主题的其他设置。</summary>
internal sealed partial class BlockGlobalStyles(ThemeRuntime runtime, ThemeSettingsStore store, IBlockStyleRegistry variants, IBlockRegistry registry) : IBlockGlobalStyles, ISeparatorGlobalStyles, IBlockGlobalStyleDrafts
{
    private const string Separator = "core/separator";
    private static readonly string[] SeparatorKeys = ["backgroundColor", "gradient", "marginTop", "marginBottom"];
    private static readonly string[] BorderGroups = ["border", "borderTop", "borderRight", "borderBottom", "borderLeft"];
    internal static IReadOnlyDictionary<string, string> BorderCss { get; } = BorderProperties();
    private static readonly string[] TextKeys = [
        "gradient", "backgroundColor", "color", "fontFamily", "fontSize", "fontStyle", "fontWeight", "lineHeight",
        "marginTop", "marginRight", "marginBottom", "marginLeft", "paddingTop", "paddingRight", "paddingBottom", "paddingLeft",
        "textAlign", "textDecoration", "textTransform", "letterSpacing", .. BorderCss.Keys,
    ];
    private static readonly string[] TypeKeys = ["color", "fontFamily", "fontSize", "fontStyle", "fontWeight", "lineHeight", "textDecoration", "textTransform", "letterSpacing"];
    private static readonly string[] MarginKeys = ["marginTop", "marginRight", "marginBottom", "marginLeft"];
    private static readonly string[] PaddingKeys = ["paddingTop", "paddingRight", "paddingBottom", "paddingLeft"];
    private static readonly string[] MediaKeys = [.. BorderCss.Keys, .. MarginKeys, "shadow"];
    internal static readonly string[] States = ["hover", "focus", "focus-visible", "active"];
    internal static readonly string[] Viewports = ["mobile", "tablet"];
    private static readonly string[] Sides = ["Top", "Right", "Bottom", "Left"];
    private static readonly string[] BackgroundKeys = ["backgroundImage", "backgroundSize", "backgroundPosition", "backgroundRepeat", "backgroundAttachment"];
    private static readonly Dictionary<string, string[]> Supported = new(StringComparer.Ordinal)
    {
        [Separator] = SeparatorKeys,
        ["core/paragraph"] = TextKeys,
        ["core/heading"] = TextKeys,
        ["core/code"] = [.. TextKeys.Where(static key => key is not ("textAlign" or "marginLeft" or "marginRight"))],
        ["core/list"] = [.. TextKeys.Where(static key => key != "textAlign")],
        ["core/buttons"] = ["rowGap", "columnGap"],
        ["core/button"] = [.. TextKeys.Where(static key => key != "textAlign" && !key.StartsWith("margin", StringComparison.Ordinal)), "width", "shadow"],
        ["core/quote"] = [.. TextKeys.Where(static key => key != "textAlign"), "blockGap", "minHeight", .. BackgroundKeys, "linkColor", "headingColor"],
        ["core/image"] = [.. BorderCss.Keys, "shadow", "marginTop", "marginRight", "marginBottom", "marginLeft"],
        ["core/group"] = [.. TextKeys.Where(static key => key != "textAlign"), "blockGap", "minHeight", .. BackgroundKeys, "shadow"],
        ["core/pullquote"] = [.. TextKeys, "minHeight", .. BackgroundKeys],
        ["core/preformatted"] = TextKeys,
        ["core/verse"] = TextKeys,
        ["core/table"] = TextKeys,
        ["core/search"] = [.. TypeKeys, .. MarginKeys],
        ["core/cover"] = [.. TextKeys.Where(static key => key != "textAlign"), "minHeight", "blockGap", "shadow"],
        ["core/columns"] = ["color", "backgroundColor", "gradient", "blockGap", .. MarginKeys, .. PaddingKeys, .. BorderCss.Keys],
        ["core/column"] = ["color", "backgroundColor", "gradient", "blockGap", .. PaddingKeys, .. BorderCss.Keys],
        ["core/gallery"] = [.. MediaKeys, "blockGap"],
        ["core/video"] = MediaKeys,
        ["core/audio"] = MediaKeys,
        ["core/site-title"] = [.. TypeKeys, .. MarginKeys],
        ["core/site-tagline"] = [.. TypeKeys, .. MarginKeys],
        ["core/post-title"] = [.. TypeKeys, .. MarginKeys],
        ["core/post-excerpt"] = [.. TypeKeys, .. MarginKeys],
        ["core/post-date"] = [.. TypeKeys, .. MarginKeys],
        ["core/post-featured-image"] = MediaKeys,
        ["core/read-more"] = [.. TypeKeys, .. MarginKeys],
        ["core/navigation"] = [.. TypeKeys, "blockGap"],
        ["core/query-pagination"] = [.. TypeKeys, .. MarginKeys, "blockGap"],
        ["core/list-item"] = [.. TypeKeys, .. MarginKeys, .. PaddingKeys],
        ["core/navigation-link"] = TypeKeys,
        ["core/social-links"] = ["backgroundColor", "gradient", "blockGap", .. MarginKeys, .. PaddingKeys],
        ["core/details"] = [.. TextKeys.Where(static key => key != "textAlign"), "blockGap", "shadow"],

    };

    internal static IEnumerable<string> ScopedBlocks => Supported.Keys.Where(static type => type != Separator).Concat(ExpandedBlocks);

    internal static bool Supports(string type) => Supported.ContainsKey(type) || ExpandedBlocks.Contains(type);

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Properties { get; } = BuildCatalog(registry, variants);

    private static string[] ScopedProperties(string type, string[] keys, IBlockStyleRegistry registry)
    {
        var result = new List<string>(keys);
        var names = registry.For(type).Select(static style => style.Name)
            .Where(static name => name is not ("default" or "fill" or "regular"));
        foreach (var name in names.Prepend(""))
        {
            var prefix = name.Length == 0 ? "" : $"variant.{name}.";
            var scoped = name.Length == 0 ? keys : keys.Where(static key => key != "width").ToArray();
            var responsive = scoped.Where(static key => key is not ("css" or "lightboxEnabled" or "duotone")).ToArray();
            var stateKeys = responsive.Where(static key => key != "width").ToArray();
            if (prefix.Length != 0)
                result.AddRange(scoped.Select(key => prefix + key));
            foreach (var viewport in Viewports)
            {
                var address = $"{prefix}viewport.{viewport}.";
                result.AddRange(responsive.Select(key => address + key));
                if (type == "core/button")
                {
                    foreach (var state in States)
                        result.AddRange(stateKeys.Select(key => $"{address}state.{state}.{key}"));
                }
            }
            if (type == "core/button")
            {
                foreach (var state in States)
                    result.AddRange(stateKeys.Select(key => $"{prefix}state.{state}.{key}"));
            }
        }
        return [.. result];
    }

    private string ActiveTheme => runtime.Theme?.Id ?? throw new InvalidOperationException("当前站点没有可编辑的主题");

    public async Task<BlockGlobalStyleState> GetAsync(CancellationToken cancellationToken)
    {
        var row = await store.FindForWriteAsync(ActiveTheme, cancellationToken);
        return Describe(row);
    }

    public async Task<BlockGlobalStyleState?> ApplyAsync(string theme, int version, IReadOnlyDictionary<string, Dictionary<string, string>> changes, CancellationToken cancellationToken)
    {
        if (changes.Count == 0 || !Valid(changes, allowReset: false))
        {
            throw new ArgumentException("无效的区块样式。", nameof(changes));
        }
        if (!string.Equals(theme, ActiveTheme, StringComparison.Ordinal))
            return null;
        var row = await store.FindForWriteAsync(theme, cancellationToken);
        var stored = ThemeSettingsStore.Read(row);
        if ((row?.Version ?? -1) != version)
        {
            // 写入已成功但响应丢失时，重试同一补丁不应制造冲突或再次递增版本。
            if (changes.All(entry => Matches(entry.Key, stored.Styles, entry.Value)))
            {
                return Describe(row);
            }
            return null;
        }
        var updated = await store.WriteAsync(theme, row, Merge(stored, changes), cancellationToken);
        return updated is null ? null : Describe(updated);
    }

    public ThemeSettings? Apply(ThemeSettings settings, IReadOnlyDictionary<string, Dictionary<string, string>> changes) =>
        !Valid(changes, allowReset: true) ? null : changes.Count == 0 ? settings : Merge(settings, changes);

    private bool Valid(IReadOnlyDictionary<string, Dictionary<string, string>> changes, bool allowReset) =>
        changes.All(block => Properties.TryGetValue(block.Key, out var keys) && block.Value is { Count: > 0 } &&
            block.Value.All(pair => keys.Contains(pair.Key, StringComparer.Ordinal) &&
                (allowReset && pair.Value == "" || IsReset(pair.Key, pair.Value) || Accepts(StyleField.Parse(pair.Key).Property, pair.Value))));

    private static ThemeSettings Merge(ThemeSettings settings, IReadOnlyDictionary<string, Dictionary<string, string>> changes)
    {
        var root = settings.Styles is { ValueKind: JsonValueKind.Object } styles
            ? JsonNode.Parse(styles.GetRawText())!.AsObject() : new JsonObject();
        var blocks = Child(Child(root, "styles"), "blocks");
        foreach (var entry in changes)
        {
            var block = Child(blocks, entry.Key);
            foreach (var (address, group) in ChangedScopes(entry.Value))
            {
                if (group.Remove("lightboxEnabled", out var lightbox))
                {
                    WriteNested(root, ["settings", .. LightboxPath(entry.Key, address.Variant)],
                        lightbox.Length == 0 ? null : JsonValue.Create(lightbox == "true"));
                }
                if (group.Count == 0)
                    continue;
                var scope = WriteScope(block, address);
                foreach (var shorthand in ReplacedShorthands(entry.Key, group))
                {
                    scope.Remove(shorthand);
                    RemoveNativeShorthand(scope, shorthand);
                }
                foreach (var (name, value) in group)
                    WriteField(scope, name, value);
                RemoveEmptyParents(scope, block);
            }
        }
        return settings with { Styles = JsonSerializer.SerializeToElement(root, JsonNodeContext.Default.JsonObject) };
    }

    private static JsonObject Child(JsonObject parent, string name)
    {
        if (parent[name] is JsonObject child)
            return child;
        var created = new JsonObject();
        parent[name] = created;
        return created;
    }

    private BlockGlobalStyleState Describe(SettingRecord? row)
    {
        var stored = ThemeSettingsStore.Read(row);
        return new BlockGlobalStyleState
        {
            Theme = ActiveTheme,
            Version = row?.Version ?? -1,
            Values = Values(runtime.EffectiveStyles(stored), runtime.EffectiveSettings(stored)),
            Inherited = Values(runtime.EffectiveStyles(stored, includeUser: false), runtime.EffectiveSettings(stored, includeUser: false)),
        };
    }

    private Dictionary<string, Dictionary<string, string>> Values(JsonElement? merged, JsonElement? settings)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (type, keys) in Properties)
        {
            var values = result[type] = new(StringComparer.Ordinal);
            foreach (var key in keys)
            {
                if (StyleField.Parse(key) is not { Property: "lightboxEnabled" } lightbox)
                    continue;
                var enabled = StyleMerge.Get(settings, string.Join('.', LightboxPath(type, lightbox.Variant)));
                if (lightbox.Variant is null)
                    enabled ??= StyleMerge.Get(settings, "lightbox.enabled");
                if (TextValue(enabled) is { } text)
                    values[key] = text;
            }

            if (StyleMerge.Get(merged, "blocks." + type) is not { ValueKind: JsonValueKind.Object } block)
                continue;
            if (type != Separator)
                ReadBorderShorthands(block, values);
            ReadShorthand(block, "margin", keys, values);
            ReadShorthand(block, "padding", keys, values);
            foreach (var key in keys)
            {
                if (StyleField.Parse(key) is { Scoped: true } address)
                {
                    if (ScopedValue(block, address) is { } scoped)
                        values[key] = scoped;
                    continue;
                }
                if (key != "lightboxEnabled" && ReadField(block, key) is { } value)
                    values[key] = value;
            }
        }
        return result;
    }

    private static Dictionary<string, string> BorderProperties()
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in BorderGroups)
        {
            var prefix = group == "border" ? group : "border-" + group[6..].ToLowerInvariant();
            keys[group + "Width"] = prefix + "-width";
            keys[group + "Style"] = prefix + "-style";
            keys[group + "Color"] = prefix + "-color";
        }
        keys["borderRadius"] = "border-radius";
        keys["borderTopLeftRadius"] = "border-top-left-radius";
        keys["borderTopRightRadius"] = "border-top-right-radius";
        keys["borderBottomLeftRadius"] = "border-bottom-left-radius";
        keys["borderBottomRightRadius"] = "border-bottom-right-radius";
        return keys;
    }

    private static void ReadBorderShorthands(JsonElement block, Dictionary<string, string> values)
    {
        if (block.TryGetProperty("borderRadius", out var radius) && radius.ValueKind == JsonValueKind.String)
        {
            var parts = radius.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is >= 2 and <= 4 && parts.All(BlockBorder.IsLength))
            {
                values["borderTopLeftRadius"] = parts[0];
                values["borderTopRightRadius"] = parts[1];
                values["borderBottomRightRadius"] = parts.ElementAtOrDefault(2) ?? parts[0];
                values["borderBottomLeftRadius"] = parts.ElementAtOrDefault(3) ?? parts[1];
            }
        }
        foreach (var group in BorderGroups)
        {
            if (!block.TryGetProperty(group, out var raw) || raw.ValueKind != JsonValueKind.String)
                continue;
            var color = new List<string>();
            foreach (var part in raw.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (BlockBorder.IsLength(part))
                    values[group + "Width"] = part;
                else if (BlockBorder.IsLineStyle(part))
                    values[group + "Style"] = part;
                else
                    color.Add(part);
            }
            if (color.Count > 0)
                values[group + "Color"] = string.Join(' ', color);
        }
    }

    private static void ReadShorthand(JsonElement block, string group, IReadOnlyList<string> keys, Dictionary<string, string> values)
    {
        if (!block.TryGetProperty(group, out var shorthand) || shorthand.ValueKind != JsonValueKind.String)
            return;
        var parts = shorthand.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 4 || parts.Any(part => !Accepts(group + "Top", part)))
            return;
        var top = parts[0];
        var right = parts.ElementAtOrDefault(1) ?? top;
        var sides = new[] { top, right, parts.ElementAtOrDefault(2) ?? top, parts.ElementAtOrDefault(3) ?? right };
        for (var i = 0; i < Sides.Length; i++)
        {
            var key = group + Sides[i];
            if (keys.Contains(key, StringComparer.Ordinal))
                values[key] = sides[i];
        }
    }

    // 文字块确认一组四边时移除用户层的简写，让没有选值的边回到主题默认。
    // 分隔符只编辑上下两边，必须保留已有简写中的左右值。
    private static IEnumerable<string> ReplacedShorthands(string type, Dictionary<string, string> changes)
    {
        if (type == Separator)
            yield break;
        foreach (var group in BorderGroups)
        {
            if (changes.ContainsKey(group + "Width") && changes.ContainsKey(group + "Style") && changes.ContainsKey(group + "Color"))
                yield return group;
        }
        foreach (var group in new[] { "margin", "padding" })
        {
            if (Sides.All(side => changes.ContainsKey(group + side)))
                yield return group;
        }
        if (Corners.All(corner => changes.ContainsKey("border" + corner + "Radius")))
            yield return "borderRadius";
    }

    private static readonly string[] Corners = ["TopLeft", "TopRight", "BottomRight", "BottomLeft"];

    private static IEnumerable<(StyleField Address, Dictionary<string, string> Values)> ChangedScopes(Dictionary<string, string> changes) =>
        changes.Select(pair => (Address: StyleField.Parse(pair.Key), pair.Value))
            .GroupBy(item => item.Address with { Property = "" })
            .Select(group => (group.Key, group.ToDictionary(item => item.Address.Property, item => item.Value, StringComparer.Ordinal)));

    private static void RemoveNativeShorthand(JsonObject scope, string key)
    {
        if (key is "padding" or "margin" && scope["spacing"] is JsonObject spacing && spacing[key] is JsonValue)
            WriteNested(scope, ["spacing", key], null);
        else if (key == "borderRadius" && scope["border"] is JsonObject border && border["radius"] is JsonValue)
            WriteNested(scope, ["border", "radius"], null);
    }

    private static bool Matches(string type, JsonElement? root, Dictionary<string, string> changes)
    {
        var styles = StyleMerge.Get(root, "styles.blocks." + type) ?? default;
        return !ReplacedShorthands(type, changes).Any(group => styles.ValueKind == JsonValueKind.Object && styles.TryGetProperty(group, out _)) &&
            changes.All(pair => StyleField.Parse(pair.Key) is { Property: "lightboxEnabled" } address
                ? TextValue(StyleMerge.Get(root, "settings." + string.Join('.', LightboxPath(type, address.Variant)))) == (pair.Value.Length == 0 ? null : pair.Value)
                : MatchesValue(styles, pair.Key, pair.Value));
    }

    private static bool MatchesValue(JsonElement styles, string key, string expected)
    {
        var address = StyleField.Parse(key);
        var actual = address.Scoped ? ScopedValue(styles, address) : ReadField(styles, key);
        key = address.Property;
        if (IsReset(key, expected))
            return actual is null;
        return key == "backgroundImage" ? actual == ImageValue(expected)
            : ElementPath(key) is not null && !key.EndsWith("Gradient", StringComparison.Ordinal)
                ? actual == BlockBorder.Color(BlockElements.StoredColor(expected)) : actual == expected;
    }

    // 表单键保留字典格式，分别在变体、视口与交互状态中存储。
    private readonly record struct StyleField(string Property, string? Variant, string? State, string? Viewport = null)
    {
        internal bool Scoped => Variant is not null || State is not null || Viewport is not null;

        internal static StyleField Parse(string key)
        {
            var parts = key.Split('.');
            return parts switch
            {
                ["variant", var variant, "viewport", var viewport, "state", var state, var property] => new(property, variant, state, viewport),
                ["variant", var variant, "viewport", var viewport, var property] => new(property, variant, null, viewport),
                ["viewport", var viewport, "state", var state, var property] => new(property, null, state, viewport),
                ["viewport", var viewport, var property] => new(property, null, null, viewport),
                ["variant", var variant, "state", var state, var property] => new(property, variant, state),
                ["variant", var variant, var property] => new(property, variant, null),
                ["state", var state, var property] => new(property, null, state),
                _ => new(key, null, null),
            };
        }
    }

    private static string? ScopedValue(JsonElement block, StyleField address)
    {
        JsonElement? scope = address.Variant is { } variant ? StyleMerge.Get(block, "variations." + variant) : block;
        if (address.Viewport is { } viewport)
            scope = StyleMerge.Get(scope, "@" + viewport);
        if (address.State is { } state)
            scope = StyleMerge.Get(scope, "states." + state) ?? StyleMerge.Get(scope, ":" + state);
        return scope is { ValueKind: JsonValueKind.Object } value ? ReadField(value, address.Property) : null;
    }

    private static JsonObject WriteScope(JsonObject block, StyleField address)
    {
        var scope = address.Variant is { } variant ? Child(Child(block, "variations"), variant) : block;
        if (address.Viewport is { } viewport)
            scope = Child(scope, "@" + viewport);
        if (address.State is { } state)
        {
            scope = address.Viewport is not null || scope[":" + state] is JsonObject
                ? Child(scope, ":" + state) : Child(Child(scope, "states"), state);
        }
        return scope;
    }

    private static string? ImageValue(string value) => BlockBackground.Read("backgroundImage", JsonSerializer.SerializeToElement(value));

    private static bool IsReset(string name, string? value) =>
        value == "" && (StyleField.Parse(name).Scoped || ElementPath(name) is not null || BorderCss.ContainsKey(name) || BackgroundKeys.Contains(name, StringComparer.Ordinal) ||
            name is "shadow" or "width" or "css" or "duotone" or "lightboxEnabled" or "writingMode" or "textIndent" or "textIndentAll" or "textColumns" or "minWidth" or "aspectRatio" or "rowGap" or "columnGap" or "marginTop" or "marginRight" or "marginBottom" or "marginLeft" or "paddingTop" or "paddingRight" or "paddingBottom" or "paddingLeft");

    // 保留早期 SDK 与 REST 客户端使用的分隔符单区块视图。
    async Task<SeparatorStyleState> ISeparatorGlobalStyles.GetAsync(CancellationToken cancellationToken) =>
        SeparatorState(await GetAsync(cancellationToken));

    async Task<SeparatorStyleState?> ISeparatorGlobalStyles.ApplyAsync(string theme, int version, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken)
    {
        var result = await ApplyAsync(theme, version, new Dictionary<string, Dictionary<string, string>> { [Separator] = new(changes) }, cancellationToken);
        return result is null ? null : SeparatorState(result);
    }

    private static SeparatorStyleState SeparatorState(BlockGlobalStyleState state) =>
        new() { Theme = state.Theme, Version = state.Version, Values = state.Values[Separator], Inherited = state.Inherited[Separator] };

    internal static bool Accepts(string name, string? value) => value is { Length: > 0 and <= 8192 } && name switch
    {
        "width" => BlockButtonWidth.IsValid(value),
        "css" => IsScopedCss(value),
        "duotone" => TokenCss.IsSlug(value),
        "lightboxEnabled" or "textIndentAll" => value is "true" or "false",
        "writingMode" => BlockTextFlow.IsWritingMode(value),
        "textIndent" => BlockTextFlow.IsIndent(value),
        "textColumns" => BlockTextFlow.ParseColumns(value) is >= 1 and <= 6,
        "aspectRatio" => IsAspectRatio(value),
        "shadow" => BlockShadow.Css(value) is not null,
        "backgroundImage" => ImageValue(value) is not null,
        _ when ElementPath(name) is not null => name.EndsWith("Gradient", StringComparison.Ordinal)
            ? BlockGradient.IsValid(value) || GradientPreset().IsMatch(value) : BlockElements.StoredColor(value) is not null,
        "backgroundSize" or "backgroundPosition" or "backgroundRepeat" or "backgroundAttachment" => BlockBackground.Read(name, JsonSerializer.SerializeToElement(value)) is not null,
        "backgroundColor" or "color" => Hex().IsMatch(value) || ColorPreset().IsMatch(value),
        "gradient" => BlockGradient.IsValid(value) || GradientPreset().IsMatch(value),
        "fontFamily" => FontFamily().IsMatch(value),
        "fontSize" => FontSize().IsMatch(value),
        "fontStyle" => value is "normal" or "italic",
        "fontWeight" => Weight().IsMatch(value),
        "textAlign" => value is "left" or "center" or "right" or "justify",
        "textDecoration" => value is "none" or "underline" or "line-through",
        "textTransform" => value is "none" or "uppercase" or "lowercase" or "capitalize",
        "letterSpacing" => value == "normal" || Length().IsMatch(value),
        "minHeight" or "minWidth" => value[0] != '-' && Length().IsMatch(value),
        "blockGap" or "rowGap" or "columnGap" or "paddingTop" or "paddingRight" or "paddingBottom" or "paddingLeft" => value[0] != '-' && (Length().IsMatch(value) || SpacingPreset().IsMatch(value)),
        "lineHeight" => LineHeight().IsMatch(value),
        "marginTop" or "marginRight" or "marginBottom" or "marginLeft" => Length().IsMatch(value) || SpacingPreset().IsMatch(value),
        _ when BorderCss.ContainsKey(name) => name.EndsWith("Color", StringComparison.Ordinal)
            ? BlockBorder.Color(value) == value
            : name.EndsWith("Style", StringComparison.Ordinal) ? BlockBorder.IsLineStyle(value) : BlockBorder.IsLength(value),
        _ => false,
    };

    [GeneratedRegex(@"\Avar\(--np-font-family-[a-z0-9][a-z0-9-]*\)\z")]
    private static partial Regex FontFamily();
    [GeneratedRegex(@"\A(?:normal|bold|[1-9][0-9]{0,2}|1000)\z")]
    private static partial Regex Weight();
    [GeneratedRegex(@"\A(?:0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh)|var\(--np-font-size-[a-z0-9][a-z0-9-]*\))\z")]
    private static partial Regex FontSize();
    [GeneratedRegex(@"\A(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)\z")]
    private static partial Regex LineHeight();
    [GeneratedRegex(@"\A#(?:[0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z")]
    private static partial Regex Hex();
    [GeneratedRegex(@"\Avar\(--np-color-[a-z0-9][a-z0-9-]*\)\z")]
    private static partial Regex ColorPreset();
    [GeneratedRegex(@"\Avar\(--wp--preset--gradient--[a-z0-9][a-z0-9-]*\)\z")]
    private static partial Regex GradientPreset();
    [GeneratedRegex(@"\Avar\(--np-spacing-[a-z0-9][a-z0-9-]*\)\z")]
    private static partial Regex SpacingPreset();
    [GeneratedRegex(@"\A(?:0|-?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex Length();
}
