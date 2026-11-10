using System.Text.Json;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Themes;

namespace NetPress.Api.Models;

/// <summary>区块定义 → <see cref="BlockDefinitionResponse"/>：枚举换成 JSON 里的名字，资源路径换成站内地址，再把区块样式并进来。</summary>
internal static class BlockMappers
{
    /// <summary>一个定义 → 响应。</summary>
    /// <param name="definition">定义。</param>
    /// <param name="styles">区块样式注册表。</param>
    /// <param name="plugins">当前 Shell 装着的插件（解析资源地址用）。</param>
    /// <param name="translator">翻译器：标题、说明、关键词、样式与变体名按当前语言出。</param>
    /// <param name="factory">按区块归属选择文本域。</param>
    /// <param name="taxonomies">文章术语变体的分类法标签来源。</param>
    /// <param name="themeTranslations">活动主题链的展示标签翻译。</param>
    /// <returns>响应。</returns>
    public static BlockDefinitionResponse ToResponse(BlockDefinition definition, IBlockStyleRegistry styles, IReadOnlyList<PluginContext> plugins, IStringLocalizer translator, IStringLocalizerFactory factory, ITaxonomyRegistry? taxonomies = null, IThemeTranslations? themeTranslations = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(styles);
        ArgumentNullException.ThrowIfNull(translator);
        translator = factory.Create(definition.PluginId, string.Empty);
        var attributes = new Dictionary<string, BlockAttributeResponse>(definition.Attributes.Count, StringComparer.Ordinal);
        foreach (var attribute in definition.Attributes)
        {
            attributes[attribute.Name] = ToResponse(attribute, translator);
        }

        return new BlockDefinitionResponse
        {
            Name = definition.Name,
            Title = ApiText.Translate(translator, definition.Title),
            Description = definition.Description is { } description ? ApiText.Translate(translator, description) : null,
            Category = definition.Category,
            Icon = definition.Icon,
            Keywords = [.. definition.Keywords.Select(keyword => ApiText.Translate(translator, keyword))],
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
                ContentRole = definition.Supports.ContentRole,
                Align = definition.Supports.Align,
                BackgroundColor = definition.Supports.BackgroundColor,
                TextColor = definition.Supports.TextColor,
                ElementColors = definition.Supports.ElementColors,
                Shadow = definition.Supports.Shadow,
                BorderControls = definition.Supports.BorderControls,
                DefaultControls = definition.Supports.DefaultControls,
                Interactivity = definition.Supports.Interactivity,
                Gradients = definition.Supports.Gradients,
                FontSize = definition.Supports.FontSize,
                FontFamily = definition.Supports.FontFamily,
                FontWeight = definition.Supports.FontWeight,
                FontStyle = definition.Supports.FontStyle,
                LineHeight = definition.Supports.LineHeight,
                LetterSpacing = definition.Supports.LetterSpacing,
                TextDecoration = definition.Supports.TextDecoration,
                TextTransform = definition.Supports.TextTransform,
                TextIndent = definition.Supports.TextIndent,
                TextColumns = definition.Supports.TextColumns,
                WritingMode = definition.Supports.WritingMode,
                FitText = definition.Supports.FitText,
                Padding = definition.Supports.Padding,
                Margin = definition.Supports.Margin,
                MinHeight = definition.Supports.MinHeight,
                MinWidth = definition.Supports.MinWidth,
                AspectRatio = definition.Supports.AspectRatio,
                Layout = definition.Supports.Layout,
                LayoutJustification = definition.Supports.LayoutJustification,
                BlockGap = definition.Supports.BlockGap,
                BlockGapAxes = definition.Supports.BlockGapAxes,
                Anchor = definition.Supports.Anchor,
                ClassName = definition.Supports.ClassName,
                Inserter = definition.Supports.Inserter,
                Lock = definition.Supports.Lock,
                Renaming = definition.Supports.Renaming,
                Visibility = definition.Supports.Visibility,
                TemplateLock = definition.Supports.TemplateLock,
            },
            Parent = definition.Parent,
            Ancestor = definition.Ancestor,
            ProvidesContext = definition.ProvidesContext,
            UsesContext = definition.UsesContext,
            Render = Name(definition.Render.Kind),
            Editor = PluginAssetUrls.Resolve(definition.Editor, definition.PluginId, plugins),
            EditorStyle = PluginAssetUrls.Resolve(definition.EditorStyle, definition.PluginId, plugins),
            Style = PluginAssetUrls.Resolve(definition.Style, definition.PluginId, plugins),
            ViewModule = PluginAssetUrls.Resolve(definition.ViewModule, definition.PluginId, plugins),
            Styles = [.. styles.For(definition.Name).Select(s => new BlockStyleResponse { Name = s.Name, Label = themeTranslations?.Find(s.PluginId, s.Label) ?? ApiText.Translate(factory.Create(s.PluginId, string.Empty), s.Label) })],
            Variations = [.. definition.Variations.Select(v => new BlockVariationResponse
            {
                IsDefault = v.IsDefault,
                Name = v.Name,
                Title = Taxonomy(v) is { } taxonomy ? ApiText.Translate(factory.Create(taxonomy.PluginId, string.Empty), taxonomy.Label) : ApiText.Translate(translator, v.Title),
                Attributes = v.Attributes,
                Icon = v.Icon,
                Description = Taxonomy(v) is { } describedTaxonomy ? translator["PostTerms.DisplayTaxonomy", ApiText.Translate(factory.Create(describedTaxonomy.PluginId, string.Empty), describedTaxonomy.Label)].Value : v.Description is { } variationDescription ? ApiText.Translate(translator, variationDescription) : null,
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

        TaxonomyDefinition? Taxonomy(BlockVariation variation) => definition.Name == "core/post-terms" && definition.PluginId == "netpress" &&
            variation.Attributes.ValueKind == JsonValueKind.Object && variation.Attributes.TryGetProperty("term", out var term) && term.ValueKind == JsonValueKind.String
                ? taxonomies?.Find(term.GetString()!) : null;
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

    private static BlockAttributeResponse ToResponse(BlockAttributeDefinition attribute, IStringLocalizer translator) => new()
    {
        Type = Name(attribute.Type),
        Title = attribute.Title is { } title ? ApiText.Translate(translator, title) : null,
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
        Bindable = attribute.Bindable,
        Role = attribute.Role,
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
