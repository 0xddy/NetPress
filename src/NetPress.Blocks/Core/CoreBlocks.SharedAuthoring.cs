namespace NetPress.Blocks;

/// <summary>核心作者能力使用同一份元数据投影到后端与编辑器后备定义。</summary>
internal static partial class CoreBlocks
{
    private static class SharedAuthoringData
    {
        // 独立类型初始化，避免外层 Default=CreateDefault 早于 partial 字段的顺序依赖。
        internal static readonly System.Text.Json.JsonElement Value = Load();

        private static System.Text.Json.JsonElement Load()
        {
            using var source = typeof(CoreBlocks).Assembly.GetManifestResourceStream("NetPress.Blocks.AuthoringSupports.json")!;
            using var document = System.Text.Json.JsonDocument.Parse(source);
            return document.RootElement.Clone();
        }
    }

    private static void AddCore(this IBlockRegistry registry, string name, Action<BlockDefinitionBuilder> configure)
    {
        var builder = new BlockDefinitionBuilder(name);
        configure(builder);
        var definition = builder.Build();
        if (SharedAuthoringData.Value.TryGetProperty(name, out var entry))
        {
            var colors = entry.TryGetProperty("elementColors", out var targets)
                ? targets.EnumerateArray().Select(static value => value.GetString()!)
                    .Where(static value => value is "link" or "heading" or "button").Distinct(StringComparer.Ordinal).ToArray()
                : definition.Supports.ElementColors;
            var hasShadow = entry.TryGetProperty("shadow", out var shadow)
                ? shadow.ValueKind == System.Text.Json.JsonValueKind.True : definition.Supports.Shadow;
            var borderControls = entry.TryGetProperty("borderControls", out var border)
                ? border.EnumerateArray().Select(static value => value.GetString()!)
                    .Where(static value => value is "color" or "width" or "style" or "radius").Distinct(StringComparer.Ordinal).ToArray()
                : definition.Supports.BorderControls;
            definition = definition with
            {
                Supports = definition.Supports with
                {
                    ContentRole = Flag(entry, "contentRole", definition.Supports.ContentRole),
                    ElementColors = colors,
                    Interactivity = entry.TryGetProperty("interactivity", out var interactivity) ? interactivity.Clone() : definition.Supports.Interactivity,
                    Shadow = hasShadow,
                    BorderControls = borderControls,
                    FontSize = Flag(entry, "fontSize", definition.Supports.FontSize),
                    FontFamily = Flag(entry, "fontFamily", definition.Supports.FontFamily),
                    FontWeight = Flag(entry, "fontWeight", definition.Supports.FontWeight),
                    FontStyle = Flag(entry, "fontStyle", definition.Supports.FontStyle),
                    LineHeight = Flag(entry, "lineHeight", definition.Supports.LineHeight),
                    TextTransform = Flag(entry, "textTransform", definition.Supports.TextTransform),
                    TextDecoration = Flag(entry, "textDecoration", definition.Supports.TextDecoration),
                    LetterSpacing = Flag(entry, "letterSpacing", definition.Supports.LetterSpacing),
                    TextColumns = Flag(entry, "textColumns", definition.Supports.TextColumns),
                    WritingMode = Flag(entry, "writingMode", definition.Supports.WritingMode),
                    Anchor = Flag(entry, "anchor", definition.Supports.Anchor),
                    Align = SupportNames(entry, "align", definition.Supports.Align),
                    BackgroundColor = Flag(entry, "backgroundColor", definition.Supports.BackgroundColor),
                    TextColor = Flag(entry, "textColor", definition.Supports.TextColor),
                    Gradients = Flag(entry, "gradients", definition.Supports.Gradients),
                    Padding = Flag(entry, "padding", definition.Supports.Padding),
                    Margin = SupportNames(entry, "margin", definition.Supports.Margin),
                    BlockGap = Flag(entry, "blockGap", definition.Supports.BlockGap),
                    BlockGapAxes = Flag(entry, "blockGapAxes", definition.Supports.BlockGapAxes),
                    Layout = Flag(entry, "layout", definition.Supports.Layout),
                    LayoutJustification = Flag(entry, "layoutJustification", definition.Supports.LayoutJustification),
                    AspectRatio = Flag(entry, "aspectRatio", definition.Supports.AspectRatio),
                    DefaultControls = Defaults(entry, definition.Supports.DefaultControls),
                },
                Attributes = colors.Count > 0 && definition.Attribute("elements") is null
                    ? [.. definition.Attributes, BlockAttributeDefinition.Record("elements")]
                    : definition.Attributes,
            };
        }
        if (SharedAuthoringData.Value.TryGetProperty(name, out var roleEntry)
            && roleEntry.TryGetProperty("attributeRoles", out var roles))
        {
            definition = definition with
            {
                Attributes = definition.Attributes.Select(attribute => roles.TryGetProperty(attribute.Name, out var role)
                    && role.GetString() is "content" or "local" ? attribute with { Role = role.GetString() } : attribute).ToArray(),
            };
        }
        registry.Add(definition);
    }

    private static bool Flag(System.Text.Json.JsonElement entry, string key, bool fallback) =>
        entry.TryGetProperty(key, out var value) && value.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False ? value.GetBoolean() : fallback;

    private static IReadOnlyList<string> SupportNames(System.Text.Json.JsonElement entry, string key, IReadOnlyList<string> fallback) =>
        entry.TryGetProperty(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Array
            ? value.EnumerateArray().Where(static item => item.ValueKind == System.Text.Json.JsonValueKind.String).Select(static item => item.GetString()!).ToArray() : fallback;

    private static IReadOnlyDictionary<string, IReadOnlyList<string>>? Defaults(System.Text.Json.JsonElement entry, IReadOnlyDictionary<string, IReadOnlyList<string>>? fallback)
    {
        if (!entry.TryGetProperty("defaultControls", out var value) || value.ValueKind != System.Text.Json.JsonValueKind.Object)
            return fallback;
        var controls = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var category in value.EnumerateObject())
            controls[category.Name] = SupportNames(value, category.Name, []);
        return controls;
    }
}
