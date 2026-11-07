using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NetPress.Blocks;
using NetPress.Data.Entities;
using NetPress.Themes;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary>只合并确认过的区块样式，保留当前主题的其他设置。</summary>
internal sealed partial class BlockGlobalStyles(ThemeRuntime runtime, ThemeSettingsStore store, IBlockStyleRegistry variants) : IBlockGlobalStyles, ISeparatorGlobalStyles, IBlockGlobalStyleDrafts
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
    internal static readonly string[] StateKeys = ["color", "backgroundColor", "gradient", "shadow", .. BorderCss.Keys];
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

    internal static IEnumerable<string> ScopedBlocks => Supported.Keys.Where(static type => type != Separator);

    internal static bool Supports(string type) => Supported.ContainsKey(type);

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Properties { get; } = Supported.ToDictionary(
        static pair => pair.Key, pair => (IReadOnlyList<string>)Array.AsReadOnly(ScopedProperties(pair.Key, pair.Value, variants)), StringComparer.Ordinal);

    private static string[] ScopedProperties(string type, string[] keys, IBlockStyleRegistry registry)
    {
        var result = new List<string>(keys);
        var names = registry.For(type).Select(static style => style.Name)
            .Where(static name => name is not ("default" or "fill" or "regular"));
        foreach (var name in names.Prepend(""))
        {
            var prefix = name.Length == 0 ? "" : $"variant.{name}.";
            if (prefix.Length != 0)
                result.AddRange(keys.Where(static key => key is not ("linkColor" or "headingColor" or "width") && !BackgroundKeys.Contains(key, StringComparer.Ordinal)).Select(key => prefix + key));
            if (type == "core/button")
            {
                foreach (var state in States)
                    result.AddRange(StateKeys.Select(key => $"{prefix}state.{state}.{key}"));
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
            if (changes.All(entry => Matches(entry.Key, StyleMerge.Get(stored.Styles, "styles.blocks." + entry.Key), entry.Value)))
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
            foreach (var group in ReplacedShorthands(entry.Key, entry.Value))
                block.Remove(group);
            foreach (var (name, value) in entry.Value)
            {
                if (StyleField.Parse(name) is { Scoped: true } address)
                    WriteScoped(block, address, value);
                else if (ElementTarget(name) is { } target)
                    SetElementText(block, target, value);
                else if (value == "")
                    block.Remove(name);
                else if (name == "backgroundImage")
                    block[name] = JsonNode.Parse(ImageValue(value)!);
                else
                    block[name] = value;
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
            Values = Values(runtime.EffectiveStyles(stored)),
            Inherited = Values(runtime.EffectiveStyles(stored, includeUser: false)),
        };
    }

    private Dictionary<string, Dictionary<string, string>> Values(JsonElement? merged)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var type in Supported.Keys)
        {
            var values = result[type] = new(StringComparer.Ordinal);
            if (StyleMerge.Get(merged, "blocks." + type) is not { ValueKind: JsonValueKind.Object } block)
                continue;
            if (type != Separator)
                ReadBorderShorthands(block, values);
            ReadShorthand(block, "margin", Supported[type], values);
            ReadShorthand(block, "padding", Supported[type], values);
            foreach (var key in Properties[type])
            {
                if (StyleField.Parse(key) is { Scoped: true } address)
                {
                    if (ScopedValue(block, address) is { } scoped)
                        values[key] = scoped;
                    continue;
                }
                if (ElementTarget(key) is { } target)
                {
                    if (ReadElementText(block, target) is { } text)
                        values[key] = text;
                    continue;
                }
                if (!block.TryGetProperty(key, out var value))
                    continue;
                if (BackgroundKeys.Contains(key, StringComparer.Ordinal))
                {
                    if (BlockBackground.Read(key, value) is { } background)
                        values[key] = background;
                }
                else if (value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                {
                    values[key] = value.ToString();
                }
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

    private static void ReadShorthand(JsonElement block, string group, string[] keys, Dictionary<string, string> values)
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
    }

    private static bool Matches(string type, JsonElement? block, Dictionary<string, string> changes) =>
        block is { ValueKind: JsonValueKind.Object } styles &&
        !ReplacedShorthands(type, changes).Any(group => styles.TryGetProperty(group, out _)) &&
        changes.All(pair => MatchesValue(styles, pair.Key, pair.Value));

    private static bool MatchesValue(JsonElement styles, string key, string expected)
    {
        if (StyleField.Parse(key) is { Scoped: true } address)
            return ScopedValue(styles, address) == (expected.Length == 0 ? null : expected);
        if (ElementTarget(key) is { } target)
            return ReadElementText(styles, target) == BlockBorder.Color(BlockElements.StoredColor(expected));
        if (IsReset(key, expected))
            return !styles.TryGetProperty(key, out _);
        if (!styles.TryGetProperty(key, out var value))
            return false;
        return key == "backgroundImage" ? BlockBackground.Read(key, value) == ImageValue(expected)
            : value.ValueKind == JsonValueKind.String && value.GetString() == expected;
    }

    // 表单键保留兼容的字典格式，存储则按变体、交互状态独立分层。
    private readonly record struct StyleField(string Property, string? Variant, string? State)
    {
        internal bool Scoped => Variant is not null || State is not null;

        internal static StyleField Parse(string key)
        {
            var parts = key.Split('.');
            return parts switch
            {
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
        if (address.State is { } state)
            scope = StyleMerge.Get(scope, "states." + state);
        if (scope is not { ValueKind: JsonValueKind.Object } value || !value.TryGetProperty(address.Property, out var raw))
            return null;
        return raw.ValueKind switch
        {
            JsonValueKind.String => raw.GetString(),
            JsonValueKind.Number => raw.ToString(),
            _ => null,
        };
    }

    private static void WriteScoped(JsonObject block, StyleField address, string value)
    {
        var scope = address.Variant is { } variant ? Child(Child(block, "variations"), variant) : block;
        if (address.State is { } state)
            scope = Child(Child(scope, "states"), state);
        if (value.Length > 0)
        {
            scope[address.Property] = value;
        }
        else
        {
            scope.Remove(address.Property);
            while (scope.Count == 0 && scope != block && scope.Parent is JsonObject parent)
            {
                parent.Remove(scope.GetPropertyName());
                scope = parent;
            }
        }
    }

    private static string? ElementTarget(string key) => key switch { "linkColor" => "link", "headingColor" => "heading", _ => null };

    private static string? ReadElementText(JsonElement block, string target) =>
        block.TryGetProperty("elements", out var elements) ? BlockElements.TextColor(elements, target) : null;

    private static void SetElementText(JsonObject block, string target, string value)
    {
        if (value.Length > 0)
        {
            Child(Child(Child(block, "elements"), target), "color")["text"] = BlockElements.StoredColor(value);
            return;
        }
        if (block["elements"] is not JsonObject elements || elements[target] is not JsonObject entry || entry["color"] is not JsonObject colors)
            return;
        colors.Remove("text");
        if (colors.Count == 0)
            entry.Remove("color");
        if (entry.Count == 0)
            elements.Remove(target);
        if (elements.Count == 0)
            block.Remove("elements");
    }

    private static string? ImageValue(string value) => BlockBackground.Read("backgroundImage", JsonSerializer.SerializeToElement(value));

    private static bool IsReset(string name, string? value) =>
        value == "" && (StyleField.Parse(name).Scoped || ElementTarget(name) is not null || BorderCss.ContainsKey(name) || BackgroundKeys.Contains(name, StringComparer.Ordinal) ||
            name is "shadow" or "width" or "rowGap" or "columnGap" or "marginTop" or "marginRight" or "marginBottom" or "marginLeft" or "paddingTop" or "paddingRight" or "paddingBottom" or "paddingLeft");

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
        "shadow" => BlockShadow.Css(value) is not null,
        "backgroundImage" => ImageValue(value) is not null,
        "linkColor" or "headingColor" => BlockElements.StoredColor(value) is not null,
        "backgroundSize" or "backgroundPosition" or "backgroundRepeat" or "backgroundAttachment" => BlockBackground.Read(name, JsonSerializer.SerializeToElement(value)) is not null,
        "backgroundColor" or "color" => Hex().IsMatch(value) || ColorPreset().IsMatch(value),
        "gradient" => BlockGradient.IsValid(value) || GradientPreset().IsMatch(value),
        "fontFamily" => FontFamily().IsMatch(value),
        "fontSize" => FontSize().IsMatch(value),
        "fontStyle" => value is "normal" or "italic",
        "fontWeight" => Weight().IsMatch(value),
        "textAlign" => value is "left" or "center" or "right",
        "textDecoration" => value is "none" or "underline" or "line-through",
        "textTransform" => value is "none" or "uppercase" or "lowercase" or "capitalize",
        "letterSpacing" => value == "normal" || Length().IsMatch(value),
        "minHeight" => value[0] != '-' && Length().IsMatch(value),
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
