using NetPress.Blocks;

namespace NetPress.Api.Models;

/// <summary>区块定义 → <see cref="BlockDefinitionResponse"/>：枚举换成 JSON 里的名字，资源路径换成站内地址，再把区块样式并进来。</summary>
internal static class BlockMappers
{
    /// <summary>一个定义 → 响应。</summary>
    /// <param name="definition">定义。</param>
    /// <param name="styles">区块样式注册表。</param>
    /// <param name="plugins">当前 Shell 装着的插件（解析资源地址用）。</param>
    /// <returns>响应。</returns>
    public static BlockDefinitionResponse ToResponse(BlockDefinition definition, IBlockStyleRegistry styles, IReadOnlyList<PluginContext> plugins)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(styles);
        var attributes = new Dictionary<string, BlockAttributeResponse>(definition.Attributes.Count, StringComparer.Ordinal);
        foreach (var attribute in definition.Attributes)
        {
            attributes[attribute.Name] = ToResponse(attribute);
        }

        return new BlockDefinitionResponse
        {
            Name = definition.Name,
            Title = definition.Title,
            Description = definition.Description,
            Category = definition.Category,
            Icon = definition.Icon,
            Keywords = definition.Keywords,
            Version = definition.Version,
            Attributes = attributes,
            Content = new BlockContentResponse
            {
                Kind = Name(definition.Content.Kind),
                Attribute = definition.Content.Attribute,
                Allowed = definition.Content.Allowed,
            },
            Supports = new BlockSupportsResponse
            {
                Align = definition.Supports.Align,
                BackgroundColor = definition.Supports.BackgroundColor,
                TextColor = definition.Supports.TextColor,
                Padding = definition.Supports.Padding,
                Margin = definition.Supports.Margin,
                Anchor = definition.Supports.Anchor,
                ClassName = definition.Supports.ClassName,
                Inserter = definition.Supports.Inserter,
            },
            Parent = definition.Parent,
            ProvidesContext = definition.ProvidesContext,
            UsesContext = definition.UsesContext,
            Render = Name(definition.Render.Kind),
            Editor = PluginAssetUrls.Resolve(definition.Editor, definition.PluginId, plugins),
            EditorStyle = PluginAssetUrls.Resolve(definition.EditorStyle, definition.PluginId, plugins),
            Style = PluginAssetUrls.Resolve(definition.Style, definition.PluginId, plugins),
            ViewModule = PluginAssetUrls.Resolve(definition.ViewModule, definition.PluginId, plugins),
            Styles = [.. styles.For(definition.Name).Select(static s => new BlockStyleResponse { Name = s.Name, Label = s.Label })],
            Variations = [.. definition.Variations.Select(static v => new BlockVariationResponse
            {
                Name = v.Name,
                Title = v.Title,
                Attributes = v.Attributes,
                Icon = v.Icon,
                Description = v.Description,
            })],
            PluginId = definition.PluginId,
            BlockHooks = definition.BlockHooks.ToDictionary(static h => h.Key, static h => h.Value switch
            {
                BlockHookPosition.Before => "before",
                BlockHookPosition.After => "after",
                BlockHookPosition.FirstChild => "firstChild",
                _ => "lastChild",
            }, StringComparer.Ordinal),
        };
    }

    /// <summary>属性类型在 JSON 里的名字。</summary>
    /// <param name="type">类型。</param>
    /// <returns>名字。</returns>
    public static string Name(BlockAttributeType type) => type switch
    {
        BlockAttributeType.Text => "string",
        BlockAttributeType.WholeNumber => "integer",
        BlockAttributeType.Number => "number",
        BlockAttributeType.Boolean => "boolean",
        BlockAttributeType.Enum => "enum",
        BlockAttributeType.List => "array",
        BlockAttributeType.Record => "object",
        BlockAttributeType.RichText => "richtext",
        BlockAttributeType.Media => "media",
        BlockAttributeType.Ref => "ref",
        BlockAttributeType.Color => "color",
        BlockAttributeType.Url => "url",
        _ => type.ToString().ToLowerInvariant(),
    };

    private static BlockAttributeResponse ToResponse(BlockAttributeDefinition attribute) => new()
    {
        Type = Name(attribute.Type),
        Title = attribute.Title,
        Default = attribute.Default,
        Required = attribute.Required,
        Values = attribute.Values,
        Min = attribute.Min,
        Max = attribute.Max,
        MaxLength = attribute.MaxLength,
        Pattern = attribute.Pattern,
        Items = attribute.Items is { } items ? Name(items) : null,
        To = attribute.To,
        Plain = attribute.Plain,
    };

    private static string Name(BlockContentKind kind) => kind switch
    {
        BlockContentKind.Inline => "inline",
        BlockContentKind.TextBlocks => "textblocks",
        BlockContentKind.Blocks => "blocks",
        _ => "none",
    };

    private static string Name(BlockRenderKind kind) => kind switch
    {
        BlockRenderKind.Liquid => "liquid",
        BlockRenderKind.Renderer => "renderer",
        _ => "none",
    };
}
