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
                Supports = definition.Supports with { ElementColors = colors, Shadow = hasShadow, BorderControls = borderControls },
                Attributes = colors.Count > 0 && definition.Attribute("elements") is null
                    ? [.. definition.Attributes, BlockAttributeDefinition.Record("elements")]
                    : definition.Attributes,
            };
        }
        registry.Add(definition);
    }
}
