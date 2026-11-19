using System.Text.Json;
using NetPress.Localization;

namespace NetPress.Blocks;

/// <summary>
/// 核心区块的定义：名字、标题、分类、图标、属性 schema、内容模型、supports、渲染器。
/// 全部有 C# 渲染器，由渲染管线按定义分发。
/// 与编辑器侧的镜像 <c>client/editor/src/schema/definitions.ts</c> 形状一致：属性名、缺省值、内容模型、parent 都按它。
/// 由 <see cref="BlockRegistryContributor"/> 在建 Shell 时登记；插件与主题可以在 <c>Plugin.Configure</c> 里 <c>shell.Blocks.Remove</c> 掉不想要的。
/// </summary>
internal static partial class CoreBlocks
{
    /// <summary>对齐的全集。</summary>
    private static readonly string[] AllAligns = ["left", "center", "right", "wide", "full"];

    /// <summary>图片的对齐：缺省 none——没有对齐 class；left 是真正的左浮动。</summary>
    private static readonly string[] ImageAligns = ["none", "left", "center", "right", "wide", "full"];

    /// <summary>图片区块「尺寸」的可选值：核心三档派生尺寸加原件（同 WordPress 媒体窗口的 image_size_names_choose）。</summary>
    private static readonly string[] ImageSizeNames = ["thumbnail", "medium", "large", "full"];

    /// <summary>只有宽屏与通栏两档（容器区块用）。</summary>
    private static readonly string[] WideAligns = ["wide", "full"];

    /// <summary>文本区块的三档对齐。</summary>
    private static readonly string[] TextAligns = ["left", "center", "right"];
    private static readonly JsonElement SiteHeadingLevels = JsonSerializer.SerializeToElement<int[]>([0, 1, 2, 3, 4, 5, 6]);
    private static readonly string[] ListStyles = ["decimal", "upper-alpha", "lower-alpha", "upper-roman", "lower-roman"];

    /// <summary>文本区块共享的排版与颜色能力。</summary>
    private static readonly BlockSupports Typography = new()
    {
        BackgroundColor = true,
        TextColor = true,
        FontSize = true,
        FontFamily = true,
        FontWeight = true,
        FontStyle = true,
        LineHeight = true,
        LetterSpacing = true,
        TextDecoration = true,
        TextTransform = true,
        Padding = true,
        Margin = ["top", "bottom", "left", "right"],
    };

    /// <summary>核心区块名（登记顺序，也是插入器里的顺序）。</summary>
    internal static IReadOnlyList<string> Names { get; } =
    [
        "core/paragraph", "core/heading", "core/list", "core/list-item", "core/quote", "core/pullquote", "core/preformatted", "core/verse", "core/math", "core/code", "core/markdown", "core/footnotes",
        "core/image", "core/icon", "core/media-text", "core/cover", "core/gallery", "core/video", "core/audio", "core/playlist", "core/playlist-track", "core/embed",
        "core/more", "core/nextpage", "core/separator", "core/buttons", "core/button", "core/columns", "core/column", "core/group",
        "core/table", "core/html", "core/freeform", PatternContent.RefBlock, TemplatePartBlock.Name,
        "core/query", "core/query-pagination", "core/query-pagination-previous", "core/query-pagination-numbers", "core/query-pagination-next", "core/query-no-results", "core/query-total",
        "core/post-template", "core/post-content", "core/post-title", "core/post-date", "core/post-excerpt", "core/read-more", "core/post-featured-image", "core/post-author", "core/post-author-name",
        "core/navigation", "core/navigation-link", "core/navigation-submenu", "core/home-link", "core/navigation-overlay-close",
        "core/site-title", "core/site-tagline", "core/spacer", "core/site-logo", "core/page-list", "core/categories", "core/latest-posts",
        "core/terms-query", "core/term-template", "core/term-name", "core/term-count", "core/term-description",
        "core/tag-cloud",
        "core/post-author-biography", "core/post-terms", "core/post-time-to-read", "core/post-comments-count", "core/post-comments-link", "core/post-comments-form",
        "core/post-navigation-link", "core/query-title", "core/loginout", "core/avatar", "core/search", "core/archives", "core/calendar", "core/breadcrumbs",
        "core/comments", "core/comment-template", "core/comments-title", "core/comment-author-name", "core/comment-date", "core/comment-content",
        "core/comment-edit-link", "core/comment-reply-link", "core/comments-pagination", "core/comments-pagination-previous", "core/comments-pagination-numbers", "core/comments-pagination-next", "core/latest-comments", "core/rss", "core/social-links", "core/social-link",
        "core/details", "core/accordion", "core/accordion-item", "core/accordion-heading", "core/accordion-panel", "core/tabs", "core/tab-list", "core/tab-panels", "core/tab-panel",
        "core/file",
        "core/shortcode",
    ];

    /// <summary>文本类区块的宽度、额外 CSS、背景梯度及边框属性。</summary>
    private static BlockDefinitionBuilder TextAppearance(this BlockDefinitionBuilder builder, IReadOnlyList<string>? widths = null)
    {
        builder.Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192));
        if (widths is not null)
            builder.Attribute(BlockAttributeDefinition.Enum("blockWidth", widths) with { Default = null });
        return builder.Borders()
            .Attribute(BlockAttributeDefinition.Text("gradient", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("customGradient", defaultValue: null));
    }

    private static BlockDefinitionBuilder Borders(this BlockDefinitionBuilder builder) =>
        builder
            .Attribute(BlockAttributeDefinition.Record("border"))
            .Attribute(BlockAttributeDefinition.Record("borderTop"))
            .Attribute(BlockAttributeDefinition.Record("borderRight"))
            .Attribute(BlockAttributeDefinition.Record("borderBottom"))
            .Attribute(BlockAttributeDefinition.Record("borderLeft"))
            .Attribute(BlockAttributeDefinition.Record("borderRadius"));

    /// <summary>查询循环里可选的排序。</summary>
    private static readonly string[] QueryOrderBy = ["date", "title", "modified", "menu_order"];

    /// <summary>文章类区块要的上下文。</summary>
    private static readonly string[] PostContext = [BlockContextKeys.ContentId, BlockContextKeys.ContentType];

    /// <summary>一份只含核心区块的、已冻结的注册表：给没有 Shell 容器的场合（单元测试、<c>new CoreBlockRenderer()</c>）兜底。</summary>
    internal static BlockRegistry Default { get; } = CreateDefault();

    /// <summary>把核心区块登记进注册表。</summary>
    /// <param name="registry">注册表（核心身份）。</param>
    internal static void Register(IBlockRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        // 图标名取自设计规范的图标集（client/npui/icons/icons.json，单一来源），
        // 用法见设计板 E2 插入器。
        registry.AddCore("core/paragraph", b => b
            .Title(I18n.Mark("Commands.Paragraph")).Category(BlockCategories.Text).Icon("paragraph")
            .Description(I18n.Mark("Common.StartWithTheBasicBuildingBlockOfAllNarrative"))
            .Attribute(BlockAttributeDefinition.RichText("text", I18n.Mark("Catalog.Text")) with { Bindable = true })
            .TextAppearance(WideAligns)
            .Attribute(BlockAttributeDefinition.Enum("align", TextAligns, I18n.Mark("Announce.Alignment")) with { Default = null })
            .Attribute(BlockAttributeDefinition.Boolean("dropCap", I18n.Mark("TypographyPanel.DropCap")))
            .Content(BlockContent.Inline("text"))
            .Supports(Typography with { Anchor = true, TextIndent = true, TextColumns = true, WritingMode = true, FitText = true })
            .RenderWith<ParagraphBlock>());

        registry.AddCore("core/heading", b => b
            .Title(I18n.Mark("Elements.Heading")).Category(BlockCategories.Text).Icon("heading")
            .Description(I18n.Mark("Common.IntroduceNewSectionsAndOrganizeContentToHelpVisitorsAnd"))
            .Keywords(I18n.Mark("Decorations.Title"), "subtitle")
            .Attribute(BlockAttributeDefinition.RichText("text", I18n.Mark("Catalog.Text")) with { Bindable = true })
            .TextAppearance(WideAligns)
            .Attribute(BlockAttributeDefinition.WholeNumber("level", I18n.Mark("Common.Level"), 2, 1, 6))
            .Attribute(BlockAttributeDefinition.List("levelOptions", BlockAttributeType.WholeNumber) with { Default = null })
            .Attribute(BlockAttributeDefinition.Enum("align", TextAligns, I18n.Mark("Announce.Alignment")) with { Default = null })
            .Variation("h1", I18n.Mark("Editor.HeadingLevel1"), new { level = 1 }, "heading-level-1")
            .Variation("h2", I18n.Mark("Editor.HeadingLevel2"), new { level = 2 }, "heading-level-2")
            .Variation("h3", I18n.Mark("Editor.HeadingLevel3"), new { level = 3 }, "heading-level-3")
            .Variation("h4", I18n.Mark("Editor.HeadingLevel4"), new { level = 4 }, "heading-level-4")
            .Variation("h5", I18n.Mark("Editor.HeadingLevel5"), new { level = 5 }, "heading-level-5")
            .Variation("h6", I18n.Mark("Editor.HeadingLevel6"), new { level = 6 }, "heading-level-6")
            .Content(BlockContent.Inline("text"))
            .Supports(Typography with { Anchor = true })
            .RenderWith<HeadingBlock>());

        registry.AddCore("core/list", b => b
            .Title(I18n.Mark("Common.List")).Category(BlockCategories.Text).Icon("list")
            .Description(I18n.Mark("Common.AnOrganizedCollectionOfItemsDisplayedInASpecificOrder"))
            .Attribute(BlockAttributeDefinition.Boolean("ordered", I18n.Mark("Common.Ordered")))
            .Attribute(BlockAttributeDefinition.WholeNumber("start", I18n.Mark("Common.Start")))
            .Attribute(BlockAttributeDefinition.Boolean("reversed"))
            .Attribute(BlockAttributeDefinition.Enum("type", ListStyles) with { Default = null })
            .TextAppearance()
            .Content(BlockContent.Blocks("core/list-item"))
            .Supports(Typography with { Anchor = true })
            .RenderWith<ListBlock>());

        registry.AddCore("core/list-item", b => b
            .Title(I18n.Mark("Main.ListItem")).Category(BlockCategories.Text).Icon("list")
            .Description(I18n.Mark("Common.AnIndividualItemWithinAList"))
            .Attribute(BlockAttributeDefinition.RichText("text", I18n.Mark("Catalog.Text")) with { Bindable = true })
            .Content(BlockContent.TextBlocks("text", "core/list"))
            .Parent("core/list")
            .Supports(Typography)
            .RenderWith<ListItemBlock>());

        registry.AddCore("core/quote", b => b
            .Title(I18n.Mark("Common.Quote")).Category(BlockCategories.Text).Icon("quote")
            .Description(I18n.Mark("Common.GiveQuotedTextVisualEmphasisInQuotingOthersWeCite"))
            .Attribute(BlockAttributeDefinition.RichText("text", I18n.Mark("Catalog.Text")))
            .Attribute(BlockAttributeDefinition.RichText("citation", I18n.Mark("Common.Citation")))
            .Attribute(BlockAttributeDefinition.Enum("citationFormat", ["html"]) with { Default = null })
            .Attribute(BlockAttributeDefinition.List("allowedBlocks", BlockAttributeType.Text) with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("backgroundImage"))
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .Attribute(BlockAttributeDefinition.Text("backgroundSize", defaultValue: null, maxLength: 64))
            .Attribute(BlockAttributeDefinition.Text("backgroundPosition", defaultValue: null, maxLength: 64))
            .Attribute(BlockAttributeDefinition.Enum("backgroundRepeat", ["repeat", "no-repeat"]) with { Default = null })
            .Attribute(BlockAttributeDefinition.Enum("backgroundAttachment", ["scroll", "fixed"]) with { Default = null })
            .TextAppearance()
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Content(BlockContent.TextBlocks("text"))
            .Supports(Typography with { Anchor = true, Align = ["left", "right", "wide", "full"], MinHeight = true, BlockGap = true })
            .RenderWith<QuoteBlock>());

        registry.AddCore("core/pullquote", b => b
            .Title(I18n.Mark("Pullquote.Title")).Category(BlockCategories.Text).Icon("pullquote")
            .Description(I18n.Mark("Pullquote.Description"))
            .Attribute(BlockAttributeDefinition.RichText("value", I18n.Mark("Catalog.Text")))
            .Attribute(BlockAttributeDefinition.RichText("citation", I18n.Mark("Common.Citation")))
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .Attribute(BlockAttributeDefinition.Record("backgroundImage"))
            .Attribute(BlockAttributeDefinition.Text("backgroundSize", defaultValue: null, maxLength: 64))
            .Attribute(BlockAttributeDefinition.Text("backgroundPosition", defaultValue: null, maxLength: 64))
            .Attribute(BlockAttributeDefinition.Enum("backgroundRepeat", ["repeat", "no-repeat"]) with { Default = null })
            .Attribute(BlockAttributeDefinition.Enum("backgroundAttachment", ["scroll", "fixed"]) with { Default = null })
            .TextAppearance()
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Content(BlockContent.Inline("value"))
            .Supports(Typography with { Anchor = true, Align = ["left", "right", "wide", "full"], MinHeight = true })
            .RenderWith<PullquoteBlock>());

        foreach (var name in new[] { "core/preformatted", "core/verse" })
        {
            var verse = name == "core/verse";
            registry.AddCore(name, b =>
            {
                b.Title(verse ? I18n.Mark("Preformatted.Poetry") : I18n.Mark("Preformatted.Title"))
                    .Description(verse ? I18n.Mark("Preformatted.PoetryDescription") : I18n.Mark("Preformatted.Description"))
                    .Category(BlockCategories.Text).Icon(verse ? "verse" : "preformatted")
                    .Attribute(BlockAttributeDefinition.RichText("content", I18n.Mark("Catalog.Text")))
                    .TextAppearance()
                    .Content(BlockContent.Inline("content"))
                    .Supports(Typography with { Anchor = true, MinHeight = verse })
                    .RenderWith<PreformattedBlock>();
                if (verse)
                {
                    b.Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
                        .Attribute(BlockAttributeDefinition.Record("elements"))
                        .Attribute(BlockAttributeDefinition.Record("backgroundImage"))
                        .Attribute(BlockAttributeDefinition.Text("backgroundSize", defaultValue: null, maxLength: 64))
                        .Attribute(BlockAttributeDefinition.Text("backgroundPosition", defaultValue: null, maxLength: 64))
                        .Attribute(BlockAttributeDefinition.Enum("backgroundRepeat", ["repeat", "no-repeat"]) with { Default = null })
                        .Attribute(BlockAttributeDefinition.Enum("backgroundAttachment", ["scroll", "fixed"]) with { Default = null });
                }
            });
        }

        registry.AddCore("core/math", b => b
            .Title(I18n.Mark("MathBlock.Title")).Description(I18n.Mark("MathBlock.Description"))
            .Category(BlockCategories.Text).Icon("math")
            .Keywords(I18n.Mark("MathBlock.Equation"), I18n.Mark("MathBlock.Formula"), "latex", I18n.Mark("MathBlock.Mathematics"))
            .Attribute(BlockAttributeDefinition.Text("latex", defaultValue: null, maxLength: 4096))
            .Attribute(BlockAttributeDefinition.Text("mathML", defaultValue: null, maxLength: 65536))
            .TextAppearance().Supports(new BlockSupports
            {
                Anchor = true,
                BackgroundColor = true,
                TextColor = true,
                FontSize = true,
                Padding = true,
                Margin = ["top", "bottom", "left", "right"],
            }).Content(BlockContent.None).RenderWith<MathBlock>());

        // text 始终是完整的字面源码，仅在作者主动格式化时另存受限行内片段。
        registry.AddCore("core/code", b => b
            .Title(I18n.Mark("Decorations.Code")).Category(BlockCategories.Text).Icon("code")
            .Description(I18n.Mark("Common.DisplayCodeSnippetsThatRespectYourSpacingAndTabs"))
            .Attribute(BlockAttributeDefinition.PlainText("text", I18n.Mark("Decorations.Code")))
            .Attribute(BlockAttributeDefinition.RichText("formattedText") with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("language", I18n.Mark("Common.Language")))
            .TextAppearance(["wide"])
            .Content(BlockContent.Inline("text"))
            .Supports(Typography with { Anchor = true, Margin = ["top", "bottom"] })
            .RenderWith<CodeBlock>());

        registry.AddCore("core/markdown", b => b
            .Title(I18n.Mark("Markdown.Title")).Category(BlockCategories.Text).Icon("code")
            .Description(I18n.Mark("Markdown.Description"))
            .Attribute(BlockAttributeDefinition.PlainText("source", I18n.Mark("Common.Source")))
            .Content(BlockContent.Inline("source"))
            .RenderWith<MarkdownBlock>());

        registry.AddCore("core/footnotes", b => b
            .Title(I18n.Mark("Footnotes.Title")).Category(BlockCategories.Text).Icon("list")
            .Description(I18n.Mark("Footnotes.Description"))
            .Attribute(BlockAttributeDefinition.List("notes", BlockAttributeType.Record))
            .TextAppearance()
            .Content(BlockContent.None)
            .Supports(Typography with { Anchor = true, Inserter = false, Multiple = false })
            .RenderWith<FootnotesBlock>());

        registry.AddCore("core/image", b => b
            .Title(I18n.Mark("Image.Image")).Category(BlockCategories.Media).Icon("media")
            .Description(I18n.Mark("Common.InsertAnImageToMakeAVisualStatement"))
            .Attribute(BlockAttributeDefinition.Media("media", I18n.Mark("InserterLibrary.Media")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Url("src", I18n.Mark("Common.URL")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Text("title", defaultValue: null) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Text("alt", I18n.Mark("Common.AlternativeText"), defaultValue: null) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.List("duotone", BlockAttributeType.Text) with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("duotonePreset", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Boolean("isDecorative", I18n.Mark("Image.Decorative")))
            .Attribute(BlockAttributeDefinition.Record("lightbox"))
            .Attribute(BlockAttributeDefinition.RichText("caption", I18n.Mark("Common.Description")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Text("width", I18n.Mark("Labels.Width"), defaultValue: null, maxLength: 512))
            .Attribute(BlockAttributeDefinition.Text("height", I18n.Mark("Common.Height"), defaultValue: null, maxLength: 512))
            .Attribute(BlockAttributeDefinition.Enum("align", ImageAligns, I18n.Mark("Announce.Alignment"), "none"))
            .Attribute(BlockAttributeDefinition.Url("link", I18n.Mark("Common.Link")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Enum("size", ImageSizeNames, I18n.Mark("DimensionsPanel.Size"), "full"))
            .Attribute(BlockAttributeDefinition.Enum("linkDestination", ["none", "media", "attachment", "custom"]))
            .Attribute(BlockAttributeDefinition.Text("aspectRatio", defaultValue: null, pattern: ImageDimensions.RatioPattern))
            .Attribute(BlockAttributeDefinition.Enum("scale", ["cover", "contain"]) with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("focalPoint"))
            .Attribute(BlockAttributeDefinition.Text("linkTarget", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("rel", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("linkClass", defaultValue: null))
            .Content(BlockContent.None)
            .Supports(new BlockSupports { Align = AllAligns, Anchor = true, Margin = ["top", "bottom", "left", "right"] })
            .RenderWith<ImageBlock>());

        registry.AddCore("core/icon", b => b
            .Title(I18n.Mark("IconBlock.Title")).Description(I18n.Mark("IconBlock.Description"))
            .Category(BlockCategories.Media).Icon("icon")
            .Keywords(I18n.Mark("IconBlock.Keyword"), "svg")
            .Attribute(BlockAttributeDefinition.Text("icon", defaultValue: null, maxLength: 201))
            .Attribute(BlockAttributeDefinition.Boolean("flipHorizontal"))
            .Attribute(BlockAttributeDefinition.Boolean("flipVertical"))
            .Attribute(BlockAttributeDefinition.Number("rotation", defaultValue: 0))
            .Attribute(BlockAttributeDefinition.Text("ariaLabel", defaultValue: null, maxLength: 4096))
            .Attribute(BlockAttributeDefinition.Text("width", defaultValue: null, maxLength: 512))
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192)).Borders()
            .Supports(new BlockSupports
            {
                Align = TextAligns,
                Anchor = true,
                TextColor = true,
                BackgroundColor = true,
                Padding = true,
                Margin = ["top", "bottom", "left", "right"],
            }).DefaultVariation("default", I18n.Mark("IconBlock.Title"), new { icon = "core/info" }, "icon")
            .Content(BlockContent.None).RenderWith<IconBlock>());

        registry.AddCore("core/media-text", b => b
            .Title(I18n.Mark("MediaText.Title")).Category(BlockCategories.Media).Icon("media-and-text")
            .Description(I18n.Mark("MediaText.Description"))
            .TextAppearance()
            .Attribute(BlockAttributeDefinition.Media("mediaId") with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Url("mediaUrl") with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Text("mediaAlt", defaultValue: "") with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Enum("mediaType", ["image", "video"]) with { Default = null })
            .Attribute(BlockAttributeDefinition.Enum("mediaPosition", ["left", "right"], defaultValue: "left"))
            .Attribute(BlockAttributeDefinition.Number("mediaWidth", defaultValue: 50, min: 0, max: 100))
            .Attribute(BlockAttributeDefinition.Text("mediaSizeSlug", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Url("mediaLink") with { Default = null })
            .Attribute(BlockAttributeDefinition.Enum("linkDestination", ["none", "media", "attachment", "custom"]) with { Default = null })
            .Attribute(BlockAttributeDefinition.Url("href") with { Default = null, Bindable = true })
            .Attribute(BlockAttributeDefinition.Text("linkTarget", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("rel", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("linkClass", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Boolean("isStackedOnMobile", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Enum("verticalAlignment", ["top", "center", "bottom"]) with { Default = null })
            .Attribute(BlockAttributeDefinition.Boolean("imageFill"))
            .Attribute(BlockAttributeDefinition.Record("focalPoint"))
            .Attribute(BlockAttributeDefinition.Boolean("useFeaturedImage"))
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .Attribute(BlockAttributeDefinition.List("allowedBlocks", BlockAttributeType.Text) with { Default = null })
            .Content(BlockContent.Blocks())
            .Supports(Typography with { Align = WideAligns, Anchor = true, TemplateLock = true })
            .RenderWith<MediaTextBlock>());

        registry.AddCore("core/cover", b => b
            .Title(I18n.Mark("Cover.Title")).Category(BlockCategories.Media).Icon("cover")
            .Description(I18n.Mark("Cover.Description"))
            .Attribute(BlockAttributeDefinition.Media("media", I18n.Mark("InserterLibrary.Media")))
            .Attribute(BlockAttributeDefinition.Url("src", I18n.Mark("Common.URL")))
            .Attribute(BlockAttributeDefinition.Text("alt", I18n.Mark("Common.AlternativeText"), defaultValue: null))
            .Attribute(BlockAttributeDefinition.Enum("backgroundType", ["image", "video", "embed-video"], defaultValue: "image"))
            .Attribute(BlockAttributeDefinition.Url("poster", I18n.Mark("VideoSettings.Poster")))
            .Attribute(BlockAttributeDefinition.Boolean("useFeaturedImage"))
            .Attribute(BlockAttributeDefinition.Text("size", defaultValue: null))
            .Attribute(BlockAttributeDefinition.WholeNumber("dimRatio", defaultValue: 100, min: 0, max: 100))
            .Attribute(BlockAttributeDefinition.Text("overlayColor", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("customOverlayColor", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Boolean("isUserOverlayColor") with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("overlayGradient", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("customOverlayGradient", defaultValue: null, maxLength: 4096))
            .Attribute(BlockAttributeDefinition.Boolean("isDark", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Enum("contentPosition", CoverBlock.Positions, defaultValue: "center center"))
            .Attribute(BlockAttributeDefinition.Record("focalPoint"))
            .Attribute(BlockAttributeDefinition.Boolean("hasParallax"))
            .Attribute(BlockAttributeDefinition.Boolean("isRepeated"))
            .Attribute(BlockAttributeDefinition.List("duotone", BlockAttributeType.Text) with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("duotonePreset", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Enum("tagName", CoverBlock.Tags, defaultValue: "div"))
            .Content(BlockContent.Blocks())
            .Supports(new BlockSupports { Align = AllAligns, MinHeight = true, Padding = true, Margin = ["top", "bottom"], Anchor = true, TemplateLock = true })
            .RenderWith<CoverBlock>());

        registry.AddCore("core/gallery", b => b
            .Title(I18n.Mark("Gallery.Gallery")).Category(BlockCategories.Media).Icon("gallery")
            .Description(I18n.Mark("Common.DisplayMultipleImagesInARichGallery"))
            .Attribute(BlockAttributeDefinition.List("items", BlockAttributeType.Media, I18n.Mark("InserterLibrary.Media")))
            .Attribute(BlockAttributeDefinition.WholeNumber("columns", I18n.Mark("Common.Columns"), min: 1, max: 8))
            .Attribute(BlockAttributeDefinition.RichText("caption", I18n.Mark("Common.Description")))
            .Attribute(BlockAttributeDefinition.Enum("linkTo", ["none", "media", "attachment", "lightbox"], defaultValue: "none"))
            .Attribute(BlockAttributeDefinition.Enum("navigationButtonType", ["icon", "text", "both"], defaultValue: "icon"))
            .Attribute(BlockAttributeDefinition.Boolean("imageCrop", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("fixedHeight", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("randomOrder"))
            .Attribute(BlockAttributeDefinition.Text("linkTarget", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("sizeSlug", defaultValue: "large"))
            .Attribute(BlockAttributeDefinition.Text("aspectRatio", defaultValue: "auto"))
            .Attribute(BlockAttributeDefinition.Record("dynamicContent"))
            .UsesContext(PostContext)
            .Content(BlockContent.Blocks("core/image"))
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
            .Supports(new BlockSupports { Align = AllAligns, Anchor = true })
            .RendersChildren()
            .RenderWith<GalleryBlock>());

        registry.AddCore("core/video", b => b
            .Title(I18n.Mark("Video.Video")).Category(BlockCategories.Media).Icon("video")
            .Description(I18n.Mark("Common.EmbedAVideoFromYourMediaLibraryOrUploadA"))
            .Supports(new BlockSupports { Align = ImageAligns })
            .Attribute(BlockAttributeDefinition.Media("media", I18n.Mark("InserterLibrary.Media")))
            .Attribute(BlockAttributeDefinition.Url("src", I18n.Mark("Common.URL")))
            .Attribute(BlockAttributeDefinition.Url("poster", I18n.Mark("Common.Cover")))
            .Attribute(BlockAttributeDefinition.Number("width") with { Default = null })
            .Attribute(BlockAttributeDefinition.Number("height") with { Default = null })
            .Attribute(BlockAttributeDefinition.RichText("caption", I18n.Mark("Common.Description")))
            .Attribute(BlockAttributeDefinition.List("tracks", BlockAttributeType.Record, I18n.Mark("VideoTracks.Title")))
            .Attribute(BlockAttributeDefinition.Boolean("autoplay", I18n.Mark("Common.Autoplay")))
            .Attribute(BlockAttributeDefinition.Boolean("loop", I18n.Mark("Common.Loop")))
            .Attribute(BlockAttributeDefinition.Boolean("muted", I18n.Mark("Common.Muted")))
            .Attribute(BlockAttributeDefinition.Boolean("controls", I18n.Mark("Common.ShowControls"), defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("playsInline", I18n.Mark("VideoSettings.PlaysInline"), defaultValue: true))
            .Attribute(BlockAttributeDefinition.Enum("preload", ["none", "metadata", "auto"], I18n.Mark("VideoSettings.Preload")) with { Default = null })
            .Attribute(BlockAttributeDefinition.Boolean("keepEmptyFrame"))
            .Variation("video", I18n.Mark("Video.Video"), new { controls = true }, "video")
            .Variation("gif", I18n.Mark("Video.Gif"), new { controls = false, loop = true, autoplay = true, muted = true, playsInline = true }, "video")
            .Content(BlockContent.None)
            .RenderWith<VideoBlock>());

        // 地址、提供者名和富文本说明独立保存；iframe 每次按 IEmbedResolver 的规则重新生成，
        // 所以没有「嵌入代码」属性——存下来的 HTML 既不可信，也会随提供者改版过期
        registry.AddCore("core/embed", b => b
            .Title(I18n.Mark("Embed.Embed")).Category(BlockCategories.Embed).Icon("embed")
            .Description(I18n.Mark("Common.AddABlockThatDisplaysContentEmbeddedFromSitesLike"))
            .Supports(new BlockSupports { Align = ImageAligns })
            .Attribute(BlockAttributeDefinition.Url("url", I18n.Mark("Common.URL")))
            .Attribute(BlockAttributeDefinition.Text("provider", I18n.Mark("Common.Source")))
            .Attribute(BlockAttributeDefinition.RichText("caption", I18n.Mark("Common.Description")))
            .Attribute(BlockAttributeDefinition.Boolean("allowResponsive", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Record("playback"))
            .Variation("youtube", I18n.Mark("Embed.YouTubeTitle"), new { provider = "youtube" }, "social:youtube", I18n.Mark("Embed.YouTubeDescription"))
            .Variation("tiktok", I18n.Mark("Embed.TikTokTitle"), new { provider = "tiktok" }, "social:tiktok", I18n.Mark("Embed.TikTokDescription"))
            .Variation("spotify", I18n.Mark("Embed.SpotifyTitle"), new { provider = "spotify" }, "social:spotify", I18n.Mark("Embed.SpotifyDescription"))
            .Variation("vimeo", I18n.Mark("Embed.VimeoTitle"), new { provider = "vimeo" }, "social:vimeo", I18n.Mark("Embed.VimeoDescription"))
            .Variation("dailymotion", I18n.Mark("Embed.DailymotionTitle"), new { provider = "dailymotion" }, "embed-dailymotion", I18n.Mark("Embed.DailymotionDescription"))
            .Variation("soundcloud", I18n.Mark("Embed.SoundCloudTitle"), new { provider = "soundcloud" }, "social:soundcloud", I18n.Mark("Embed.SoundCloudDescription"))
            .Variation("mixcloud", I18n.Mark("Embed.MixcloudTitle"), new { provider = "mixcloud" }, "audio", I18n.Mark("Embed.MixcloudDescription"))
            .Variation("reverbnation", I18n.Mark("Embed.ReverbNationTitle"), new { provider = "reverbnation" }, "audio", I18n.Mark("Embed.ReverbNationDescription"))
            .Variation("speaker-deck", I18n.Mark("Embed.SpeakerDeckTitle"), new { provider = "speaker-deck" }, "embed", I18n.Mark("Embed.SpeakerDeckDescription"))
            .Variation("flickr", I18n.Mark("Embed.FlickrTitle"), new { provider = "flickr" }, "image", I18n.Mark("Embed.FlickrDescription"))
            .Variation("cloudup", I18n.Mark("Embed.CloudupTitle"), new { provider = "cloudup" }, "image", I18n.Mark("Embed.CloudupDescription"))
            .Variation("issuu", I18n.Mark("Embed.IssuuTitle"), new { provider = "issuu" }, "embed", I18n.Mark("Embed.IssuuDescription"))
            .Variation("scribd", I18n.Mark("Embed.ScribdTitle"), new { provider = "scribd" }, "embed", I18n.Mark("Embed.ScribdDescription"))
            .Variation("pinterest", I18n.Mark("Embed.PinterestTitle"), new { provider = "pinterest" }, "social:pinterest", I18n.Mark("Embed.PinterestDescription"))
            .Variation("amazon-kindle", I18n.Mark("Embed.KindleTitle"), new { provider = "amazon-kindle" }, "social:amazon", I18n.Mark("Embed.KindleDescription"))
            .Variation("reddit", I18n.Mark("Embed.RedditTitle"), new { provider = "reddit" }, "social:reddit", I18n.Mark("Embed.RedditDescription"))
            .Variation("bluesky", I18n.Mark("Embed.BlueskyTitle"), new { provider = "bluesky" }, "social:bluesky", I18n.Mark("Embed.BlueskyDescription"))
            .Variation("tumblr", I18n.Mark("Embed.TumblrTitle"), new { provider = "tumblr" }, "social:tumblr", I18n.Mark("Embed.TumblrDescription"))
            .Variation("twitter", I18n.Mark("Embed.XTitle"), new { provider = "twitter" }, "social:x", I18n.Mark("Embed.XDescription"))
            .Variation("ted", I18n.Mark("Embed.TedTitle"), new { provider = "ted" }, "video", I18n.Mark("Embed.TedDescription"))
            .Variation("videopress", I18n.Mark("Embed.VideoPressTitle"), new { provider = "videopress" }, "video", I18n.Mark("Embed.VideoPressDescription"))
            .Variation("wordpress-tv", I18n.Mark("Embed.WordPressTvTitle"), new { provider = "wordpress-tv" }, "video", I18n.Mark("Embed.WordPressTvDescription"))
            .Variation("pocket-casts", I18n.Mark("Embed.PocketCastsTitle"), new { provider = "pocket-casts" }, "audio", I18n.Mark("Embed.PocketCastsDescription"))
            .Content(BlockContent.None)
            .RenderWith<EmbedBlock>());

        registry.AddCore("core/more", b => b
            .Title(I18n.Mark("ContentBoundary.More")).Category(BlockCategories.Design).Icon("more")
            .Description(I18n.Mark("ContentBoundary.MoreDescription"))
            .Supports(new BlockSupports { Multiple = false, ClassName = false, Visibility = false })
            .Attribute(BlockAttributeDefinition.Text("customText", I18n.Mark("CoreBlocks.ReadMoreText"), "", maxLength: 8192))
            .Attribute(BlockAttributeDefinition.Boolean("noTeaser", I18n.Mark("ContentBoundary.HideExcerpt")))
            .UsesContext(PostContext)
            .Content(BlockContent.None)
            .RenderWith<MoreBlock>());

        registry.AddCore("core/nextpage", b => b
            .Title(I18n.Mark("ContentBoundary.PageBreak")).Category(BlockCategories.Design).Icon("page")
            .Description(I18n.Mark("ContentBoundary.PageBreakDescription"))
            .Supports(new BlockSupports { ClassName = false, Visibility = false })
            .Content(BlockContent.None)
            .RenderWith<NextPageBlock>());

        registry.AddCore("core/separator", b => b
            .Title(I18n.Mark("Common.Separator")).Category(BlockCategories.Design).Icon("separator")
            .Description(I18n.Mark("Common.CreateABreakBetweenIdeasOrSectionsWithAHorizontal"))
            .Supports(new BlockSupports { Align = ImageAligns, Anchor = true, BackgroundColor = true, Margin = ["top", "bottom"] })
            .Attribute(BlockAttributeDefinition.Enum("tagName", ["hr", "div"], I18n.Mark("Separator.Element"), "hr"))
            .Attribute(BlockAttributeDefinition.Text("gradient", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("customGradient", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
            .Attribute(BlockAttributeDefinition.Enum("opacity", ["alpha-channel", "css"], I18n.Mark("Separator.Opacity"), "alpha-channel"))
            .Content(BlockContent.None)
            .RenderWith<SeparatorBlock>());

        registry.AddCore("core/buttons", b => b
            .Title(I18n.Mark("Common.Buttons")).Category(BlockCategories.Design).Icon("button")
            .Description(I18n.Mark("Common.PromptVisitorsToTakeActionWithAGroupOfButton"))
            .Supports(new BlockSupports { Align = WideAligns })
            .Attribute(BlockAttributeDefinition.Record("layout", I18n.Mark("LayoutPanel.Layout")))
            .Attribute(BlockAttributeDefinition.Record("buttonGap"))
            .Content(BlockContent.Blocks("core/button"))
            .RenderWith<ButtonsBlock>());

        registry.AddCore("core/button", b => b
            .Title(I18n.Mark("Common.Button")).Category(BlockCategories.Design).Icon("button")
            .Description(I18n.Mark("Common.PromptVisitorsToTakeActionWithAButtonStyleLink"))
            .Attribute(BlockAttributeDefinition.Enum("tagName", ["a", "button"], I18n.Mark("QueryPanel.Tag"), "a"))
            .Attribute(BlockAttributeDefinition.Enum("type", ["button", "submit", "reset"], defaultValue: "button"))
            .Attribute(BlockAttributeDefinition.Text("title", defaultValue: null))
            .Attribute(BlockAttributeDefinition.RichText("text", I18n.Mark("Catalog.Text")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Url("url", I18n.Mark("Common.URL")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Text("target", I18n.Mark("Common.LinkTarget"), defaultValue: null) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Text("rel", defaultValue: null) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Text("style", I18n.Mark("Announce.Style")))
            .Attribute(BlockAttributeDefinition.Enum("textAlign", ["left", "center", "right"], I18n.Mark("BlockTools.AlignText")) with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("buttonWidth", defaultValue: null))
            .TextAppearance()
            .Supports(Typography with { Anchor = true, Margin = [] })
            .Content(BlockContent.Inline("text"))
            .Parent("core/buttons")
            .RenderWith<ButtonBlock>());

        registry.AddCore("core/columns", b => b
            .Title(I18n.Mark("Blocks.Columns")).Category(BlockCategories.Design).Icon("columns")
            .Description(I18n.Mark("Common.DisplayContentInMultipleColumnsWithBlocksAddedToEach"))
            .Attribute(BlockAttributeDefinition.Enum("verticalAlign", ["top", "center", "bottom"], I18n.Mark("Common.VerticalAlignment"), "top"))
            .Attribute(BlockAttributeDefinition.Boolean("isStackedOnMobile", defaultValue: true))
            .Content(BlockContent.Blocks("core/column"))
            .Supports(new BlockSupports { Align = WideAligns, Anchor = true, TemplateLock = true })
            .RenderWith<ColumnsBlock>());

        registry.AddCore("core/column", b => b
            .Title(I18n.Mark("Blocks.Columns")).Category(BlockCategories.Design).Icon("columns")
            .Description(I18n.Mark("Common.ASingleColumnWithinAColumnsBlock"))
            .Attribute(BlockAttributeDefinition.Text("width", I18n.Mark("Common.Width")))
            .Attribute(BlockAttributeDefinition.Enum("verticalAlign", ["top", "center", "bottom", "stretch"]) with { Default = null })
            .Content(BlockContent.Blocks())
            .Parent("core/columns")
            .Supports(new BlockSupports { TemplateLock = true })
            .RenderWith<ColumnBlock>());

        registry.AddCore("core/group", b => b
            .Title(I18n.Mark("Common.Group")).Category(BlockCategories.Design).Icon("group")
            .Description(I18n.Mark("Common.GatherBlocksInALayoutContainer"))
            .Borders()
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .Attribute(BlockAttributeDefinition.Record("backgroundImage"))
            .Attribute(BlockAttributeDefinition.Text("backgroundSize", defaultValue: null, maxLength: 64))
            .Attribute(BlockAttributeDefinition.Text("backgroundPosition", defaultValue: null, maxLength: 64))
            .Attribute(BlockAttributeDefinition.Enum("backgroundRepeat", ["repeat", "no-repeat"]) with { Default = null })
            .Attribute(BlockAttributeDefinition.Enum("backgroundAttachment", ["scroll", "fixed"]) with { Default = null })
            .Variation("group-row", I18n.Mark("GroupLayout.Row"), new { layout = new { type = "flex", flexWrap = "nowrap" } }, "row", I18n.Mark("GroupLayout.RowDescription"))
            .Variation("group-stack", I18n.Mark("GroupLayout.Stack"), new { layout = new { type = "flex", orientation = "vertical" } }, "stack", I18n.Mark("GroupLayout.StackDescription"))
            .Variation("group-grid", I18n.Mark("GroupLayout.Grid"), new { layout = new { type = "grid" } }, "grid", I18n.Mark("GroupLayout.GridDescription"))
            .Attribute(BlockAttributeDefinition.Enum("tagName", ["div", "header", "main", "section", "article", "aside", "footer", "nav"], I18n.Mark("QueryPanel.Tag"), "div"))
            .Attribute(BlockAttributeDefinition.Text("ariaLabel", I18n.Mark("MenuItemRows.NavigationLabel"), defaultValue: null, maxLength: 256))
            .Attribute(BlockAttributeDefinition.Enum("position", ["default", "sticky"], I18n.Mark("Group.Position"), "default"))
            .Content(BlockContent.Blocks())
            .Supports(new BlockSupports
            {
                Align = WideAligns,
                BackgroundColor = true,
                TextColor = true,
                Padding = true,
                Margin = ["top", "bottom"],
                MinHeight = true,
                MinWidth = true,
                Layout = true,
                LineHeight = true,
                BlockGap = true,
                Anchor = true,
                TemplateLock = true,
            })
            .RenderWith<GroupBlock>());

        // rows 是「对象元素的数组」，每个元素的形状固定为 { "cells": [richtext, …] }：属性类型系统的 items 只能写一层，
        // 表达不了「数组的数组」，所以用这个约定代替嵌套类型——BlockSanitizer 按「数组 + 对象元素」认出表格型属性，
        // 清洗每格的行内富文本（见 TableBlock 的注释）
        registry.AddCore("core/table", b => b
            .Title(I18n.Mark("Common.Table")).Category(BlockCategories.Text).Icon("table")
            .Description(I18n.Mark("Common.CreateStructuredContentInRowsAndColumnsToDisplayInformation"))
            .Attribute(BlockAttributeDefinition.List("rows", BlockAttributeType.Record, I18n.Mark("Common.Rows")))
            .Attribute(BlockAttributeDefinition.Boolean("hasHeader", I18n.Mark("Common.HeaderRow")))
            .Attribute(BlockAttributeDefinition.WholeNumber("headerRowCount", defaultValue: 0, min: 0, max: 1000))
            .Attribute(BlockAttributeDefinition.WholeNumber("footerRowCount", defaultValue: 0, min: 0, max: 1000))
            .Attribute(BlockAttributeDefinition.Boolean("hasFixedLayout", defaultValue: false))
            .Attribute(BlockAttributeDefinition.RichText("caption", I18n.Mark("Common.Description")))
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
            .Content(BlockContent.None)
            .RenderWith<TableBlock>());

        registry.AddCore("core/html", b => b
            .Title(I18n.Mark("Common.CustomHTML")).Category(BlockCategories.Text).Icon("code")
            .Description(I18n.Mark("Common.AddCustomHTMLCodeAndPreviewItAsYouEdit"))
            .Attribute(BlockAttributeDefinition.Text("html", "HTML"))
            .Content(BlockContent.None)
            .RenderWith<HtmlBlock>());

        // 经典：经典编辑器（默认的编辑方式，照 WordPress）存下的整段 HTML；渲染时自动分段
        registry.AddCore("core/freeform", b => b
            .Title(I18n.Mark("CoreBlocks.Classic")).Category(BlockCategories.Text).Icon("classic")
            .Description(I18n.Mark("ClassicBlock.Description"))
            .Attribute(BlockAttributeDefinition.Text("html", "HTML"))
            .Content(BlockContent.None)
            .RenderWith<FreeformBlock>());

        // 同步样板的引用（WordPress 的 core/block）：只由插入器的「样板」页签与「创建样板」插入，所以不进区块列表；
        // 现读原件，引用可保存按块名与 WordPress 属性键组织的实例覆盖。
        registry.AddCore(PatternContent.RefBlock, b => b
            .Title(I18n.Mark("PatternsPanel.SyncedPattern")).Category(BlockCategories.Design).Icon("layout")
            .Description(I18n.Mark("CoreBlocks.ReferencesASyncedPatternWhenThePatternChangesEveryPlace"))
            .Keywords(I18n.Mark("PostsPlugin.Pattern"), I18n.Mark("PostsPlugin.Synced"), "pattern")
            .Attribute(BlockAttributeDefinition.WholeNumber("ref", I18n.Mark("PostsPlugin.Pattern"), min: 1))
            .Attribute(BlockAttributeDefinition.Record("content"))
            .Content(BlockContent.None)
            .Supports(new BlockSupports { ClassName = false, Inserter = false })
            .RenderWith<PatternRefBlock>());

        registry.AddCore(TemplatePartBlock.Name, b => b
            .Title(I18n.Mark("Navigation.TemplatePart")).Category(BlockCategories.Theme).Icon("layout")
            .Attribute(BlockAttributeDefinition.Text("slug", maxLength: 100))
            .Attribute(BlockAttributeDefinition.Enum("tagName", ["div", "header", "footer", "aside", "section", "nav"], defaultValue: "div"))
            .Content(BlockContent.None)
            .Supports(new BlockSupports { Inserter = false, Anchor = true })
            .RenderWith<TemplatePartBlock>());

        // 查询循环（WordPress 的 core/query）：查询条件摊平成属性；自己渲染子区块，把组好的查询作为上下文 query 交下去
        registry.AddCore("core/query", b => b
            .Title(I18n.Mark("QueryStarter.QueryLoop")).Category(BlockCategories.Theme).Icon("loop")
            .Description(I18n.Mark("CoreBlocks.AnAdvancedBlockThatAllowsDisplayingPostTypesBasedOn"))
            .Keywords(I18n.Mark("CoreBlocks.Query"), I18n.Mark("Common.Loop"), I18n.Mark("CoreBlocks.PostList"), "query")
            .Attribute(BlockAttributeDefinition.Text("postType", I18n.Mark("CoreBlocks.ContentType"), "post"))
            .Attribute(BlockAttributeDefinition.WholeNumber("perPage", I18n.Mark("CoreBlocks.PostsPerPage"), 10, 1, 100))
            .Attribute(BlockAttributeDefinition.WholeNumber("offset", I18n.Mark("QueryPanel.Offset"), 0, 0))
            .Attribute(BlockAttributeDefinition.WholeNumber("pages", I18n.Mark("QueryPanel.MaxPagesToShow"), 0, 0))
            .Attribute(BlockAttributeDefinition.Text("taxonomy", I18n.Mark("CoreBlocks.FilterByTaxonomy")))
            .Attribute(BlockAttributeDefinition.Text("terms", I18n.Mark("CoreBlocks.TermsSlugsCommaSeparated")))
            .Attribute(BlockAttributeDefinition.List("termFilters", BlockAttributeType.Record, I18n.Mark("QueryPanel.Taxonomy")))
            .Attribute(BlockAttributeDefinition.WholeNumber("author", I18n.Mark("CoreBlocks.AuthorID"), min: 1))
            .Attribute(BlockAttributeDefinition.List("authors", BlockAttributeType.WholeNumber))
            .Attribute(BlockAttributeDefinition.List("parents", BlockAttributeType.WholeNumber))
            .Attribute(BlockAttributeDefinition.List("exclude", BlockAttributeType.WholeNumber))
            .Attribute(BlockAttributeDefinition.List("formats", BlockAttributeType.Text))
            .Attribute(BlockAttributeDefinition.Text("search", I18n.Mark("CoreBlocks.SearchTerm")))
            .Attribute(BlockAttributeDefinition.Enum("orderBy", QueryOrderBy, I18n.Mark("Rows.Order"), "date"))
            .Attribute(BlockAttributeDefinition.Enum("order", ["desc", "asc"], I18n.Mark("CoreBlocks.Order"), "desc"))
            .Attribute(BlockAttributeDefinition.Enum("sticky", ["", "ignore", "exclude", "only"], I18n.Mark("Rows.Sticky"), ""))
            .Attribute(BlockAttributeDefinition.Boolean("inherit", I18n.Mark("CoreBlocks.InheritQueryFromTemplate")))
            .Attribute(BlockAttributeDefinition.Boolean("excludeCurrent", I18n.Mark("CoreBlocks.ExcludeCurrentContent")))
            .Attribute(BlockAttributeDefinition.Boolean("enhancedPagination", defaultValue: false))
            .Attribute(BlockAttributeDefinition.Record("layout"))
            .Attribute(BlockAttributeDefinition.Enum("tagName", ["div", "section", "main", "aside"], I18n.Mark("QueryPanel.Tag"), "div"))
            .Content(BlockContent.Blocks())
            .ProvidesContext(BlockContextKeys.Query)
            .Supports(new BlockSupports { Align = WideAligns, Anchor = true, Layout = true })
            .RendersChildren()
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
            .RenderWith<QueryBlock>());

        registry.AddCore("core/query-pagination", b => b
            .Title(I18n.Mark("Querypagination.Pagination")).Category(BlockCategories.Theme).Icon("query-pagination")
            .Description(I18n.Mark("CoreBlocks.DisplaysAPaginatedNavigationToNextPreviousSetOfPosts"))
            .Attribute(BlockAttributeDefinition.Enum("paginationArrow", ["none", "arrow", "chevron"], I18n.Mark("QueryPaginationPanel.Arrow"), "none"))
            .Attribute(BlockAttributeDefinition.Boolean("showLabel", I18n.Mark("QueryPaginationPanel.ShowLabelText"), true))
            .Content(BlockContent.Blocks("core/query-pagination-previous", "core/query-pagination-numbers", "core/query-pagination-next"))
            .Ancestor("core/query")
            .UsesContext(BlockContextKeys.Query)
            .Supports(new BlockSupports { Align = WideAligns, BackgroundColor = true, TextColor = true, Anchor = true })
            .RendersChildren()
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
            .Attribute(BlockAttributeDefinition.Record("layout") with { Default = JsonSerializer.SerializeToElement(new { type = "flex" }) })
            .RenderWith<QueryPaginationBlock>());

        registry.AddCore("core/query-pagination-previous", b => b
            .Title(I18n.Mark("Querypagination.PreviousPage")).Category(BlockCategories.Theme).Icon("query-pagination-previous")
            .Description(I18n.Mark("CoreBlocks.DisplaysThePreviousPostsPageLink"))
            .Attribute(BlockAttributeDefinition.RichText("label", I18n.Mark("Querypagination.PreviousPageLink")))
            .Content(BlockContent.Inline("label"))
            .Parent("core/query-pagination")
            .UsesContext(BlockContextKeys.Query)
            .Supports(new BlockSupports { BackgroundColor = true, TextColor = true })
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
            .RenderWith<QueryPaginationLinkBlock>());

        registry.AddCore("core/query-pagination-numbers", b => b
            .Title(I18n.Mark("CoreBlocks.PageNumbers")).Category(BlockCategories.Theme).Icon("query-pagination-numbers")
            .Description(I18n.Mark("CoreBlocks.DisplaysAListOfPageNumbersForPagination"))
            .Attribute(BlockAttributeDefinition.WholeNumber("midSize", I18n.Mark("QueryPaginationPanel.NumberOfLinks"), 2, 0, 5))
            .Content(BlockContent.None)
            .Parent("core/query-pagination")
            .UsesContext(BlockContextKeys.Query)
            .Supports(new BlockSupports { BackgroundColor = true, TextColor = true })
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
            .RenderWith<QueryPaginationNumbersBlock>());

        registry.AddCore("core/query-pagination-next", b => b
            .Title(I18n.Mark("Querypagination.NextPage")).Category(BlockCategories.Theme).Icon("query-pagination-next")
            .Description(I18n.Mark("CoreBlocks.DisplaysTheNextPostsPageLink"))
            .Attribute(BlockAttributeDefinition.RichText("label", I18n.Mark("Querypagination.NextPageLink")))
            .Content(BlockContent.Inline("label"))
            .Parent("core/query-pagination")
            .UsesContext(BlockContextKeys.Query)
            .Supports(new BlockSupports { BackgroundColor = true, TextColor = true })
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
            .RenderWith<QueryPaginationLinkBlock>());

        registry.AddCore("core/query-no-results", b => b
            .Title(I18n.Mark("CoreBlocks.NoResults")).Category(BlockCategories.Theme).Icon("loop")
            .Description(I18n.Mark("CoreBlocks.ContainsTheBlockElementsUsedToRenderContentWhenNo"))
            .Content(BlockContent.Blocks())
            .Ancestor("core/query")
            .UsesContext(BlockContextKeys.Query)
            .Supports(new BlockSupports { BackgroundColor = true, TextColor = true, Anchor = true })
            .RendersChildren()
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
            .RenderWith<QueryNoResultsBlock>());

        registry.AddCore("core/query-total", b => b
            .Title(I18n.Mark("QueryTotal.Title")).Description(I18n.Mark("QueryTotal.Description"))
            .Category(BlockCategories.Theme).Icon("loop").Ancestor("core/query").UsesContext(BlockContextKeys.Query)
            .Attribute(BlockAttributeDefinition.Enum("displayType", ["total-results", "range-display"], I18n.Mark("QueryTotal.Display"), "total-results"))
            .TextAppearance().Content(BlockContent.None)
            .Supports(Typography with { Anchor = true, Align = WideAligns, Gradients = true, BorderControls = ["color", "style", "width", "radius"] })
            .RenderWith<QueryTotalBlock>());

        registry.AddCore("core/post-template", b => b
            .Title(I18n.Mark("CoreBlocks.PostTemplate")).Category(BlockCategories.Theme).Icon("posts")
            .Description(I18n.Mark("CoreBlocks.ContainsTheBlockElementsUsedToRenderAPostLike"))
            .Content(BlockContent.Blocks())
            .Ancestor("core/query")
            .UsesContext(BlockContextKeys.Query)
            .ProvidesContext(PostContext)
            .Attribute(BlockAttributeDefinition.Record("layout"))
            .Attribute(BlockAttributeDefinition.Enum("align", ["none", "wide", "full"], defaultValue: "none"))
            .Supports(new BlockSupports { Layout = true, Align = WideAligns })
            .RendersChildren()
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
            .RenderWith<PostTemplateBlock>());

        registry.AddCore("core/post-content", b => b
            .Title(I18n.Mark("PostContent.Title")).Description(I18n.Mark("PostContent.Description"))
            .Category(BlockCategories.Theme).Icon("post-content")
            .Attribute(BlockAttributeDefinition.Enum("tagName", ["div", "main", "section", "article"], defaultValue: "div"))
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .Attribute(BlockAttributeDefinition.Record("layout"))
            .Attribute(BlockAttributeDefinition.Record("backgroundImage"))
            .Attribute(BlockAttributeDefinition.Text("backgroundSize", defaultValue: null, maxLength: 64))
            .Attribute(BlockAttributeDefinition.Text("backgroundPosition", defaultValue: null, maxLength: 64))
            .Attribute(BlockAttributeDefinition.Enum("backgroundRepeat", ["repeat", "no-repeat"]) with { Default = null })
            .TextAppearance(WideAligns).Content(BlockContent.None).UsesContext(PostContext)
            .Supports(Typography with { Anchor = true, Align = WideAligns, MinHeight = true, Layout = true, BlockGap = true })
            .RenderWith<PostContentBlock>());

        registry.AddCore("core/post-title", b => b
            .Title(I18n.Mark("Decorations.Title")).Category(BlockCategories.Theme).Icon("heading")
            .Description(I18n.Mark("CoreBlocks.DisplayTheTitleOfAPostPageOrAnyOther"))
            .Attribute(BlockAttributeDefinition.WholeNumber("level", I18n.Mark("Common.Level"), 2, 0, 6))
            .Attribute(BlockAttributeDefinition.Boolean("isLink", I18n.Mark("CoreBlocks.LinkToPost")))
            .Attribute(BlockAttributeDefinition.Text("rel", defaultValue: ""))
            .Attribute(BlockAttributeDefinition.Text("linkTarget", defaultValue: "_self"))
            .Attribute(BlockAttributeDefinition.List("levelOptions", BlockAttributeType.WholeNumber) with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("placeholder", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance(WideAligns)
            .Content(BlockContent.None)
            .UsesContext(PostContext)
            .Supports(new BlockSupports { TextColor = true, Anchor = true })
            .RenderWith<PostTitleBlock>());

        registry.AddCore("core/post-date", b => b
            .Title(I18n.Mark("DateTimePicker.Date")).Category(BlockCategories.Theme).Icon("calendar")
            .Description(I18n.Mark("CoreBlocks.DisplayACustomDate"))
            .Attribute(BlockAttributeDefinition.Text("datetime", I18n.Mark("DateTimePicker.Date"), defaultValue: null) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Text("format", I18n.Mark("CoreBlocks.DateFormatEmptyUsesTheSiteSetting")))
            .Attribute(BlockAttributeDefinition.Text("wpDateFormat", I18n.Mark("SiteSettingsPage.DateFormat"), defaultValue: null))
            .Variation("post-date", I18n.Mark("PostDateSettings.PostDate"), new { displayType = "date" }, "calendar", I18n.Mark("PostDateSettings.PostDateDescription"))
            .Variation("post-date-modified", I18n.Mark("BlockBindingRegistry.ModifiedDate"), new { displayType = "modified", className = "wp-block-post-date__modified-date" }, "calendar", I18n.Mark("PostDateSettings.ModifiedDateDescription"))
            .Attribute(BlockAttributeDefinition.Enum("displayType", ["date", "modified"], I18n.Mark("QueryPanel.Show"), "date"))
            .Attribute(BlockAttributeDefinition.Boolean("isLink", I18n.Mark("CoreBlocks.LinkToPost")))
            .Content(BlockContent.None)
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Supports(Typography with { Anchor = true })
            .UsesContext(PostContext)
            .RenderWith<PostDateBlock>());

        registry.AddCore("core/post-excerpt", b => b
            .Version(2).Migrate(static (attrs, _) =>
            {
                if (!attrs.ContainsKey("excerptLength"))
                    attrs["excerptLength"] = null;
                return attrs;
            })
            .Title(I18n.Mark("PostSummary.Excerpt")).Category(BlockCategories.Theme).Icon("paragraph")
            .Description(I18n.Mark("CoreBlocks.DisplayThePostExcerpt"))
            .Attribute(BlockAttributeDefinition.WholeNumber("length", I18n.Mark("CoreBlocks.ExcerptLength"), 120, 1, 1000))
            .Attribute(BlockAttributeDefinition.RichText("moreText", I18n.Mark("CoreBlocks.ReadMoreText")))
            .Attribute(BlockAttributeDefinition.WholeNumber("excerptLength", defaultValue: 55, min: 0, max: 100))
            .Attribute(BlockAttributeDefinition.Boolean("showMoreOnNewLine", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .Content(BlockContent.None)
            .UsesContext(PostContext)
            .RenderWith<PostExcerptBlock>());

        registry.AddCore("core/read-more", b => b
            .Title(I18n.Mark("ReadMore.Title")).Description(I18n.Mark("ReadMore.Description"))
            .Category(BlockCategories.Theme).Icon("link")
            .Attribute(BlockAttributeDefinition.RichText("content", I18n.Mark("ReadMore.LinkText")))
            .Attribute(BlockAttributeDefinition.Text("linkTarget", defaultValue: "_self", maxLength: 256))
            .TextAppearance()
            .Content(BlockContent.Inline("content"))
            .UsesContext(PostContext)
            .Supports(Typography with { Anchor = true, Margin = ["top", "bottom"] })
            .RenderWith<ReadMoreBlock>());

        registry.AddCore("core/post-featured-image", b => b
            .Title(I18n.Mark("CoreBlocks.PostFeaturedImage")).Category(BlockCategories.Theme).Icon("media")
            .Description(I18n.Mark("CoreBlocks.DisplayAPostSFeaturedImage"))
            .Attribute(BlockAttributeDefinition.Enum("size", ImageSizeNames, I18n.Mark("DimensionsPanel.Size"), "large"))
            .Attribute(BlockAttributeDefinition.Boolean("isLink", I18n.Mark("CoreBlocks.LinkToPost")))
            .Attribute(BlockAttributeDefinition.Boolean("useFirstImageFromPost"))
            .Attribute(BlockAttributeDefinition.Text("linkTarget", defaultValue: "_self"))
            .Attribute(BlockAttributeDefinition.Text("rel", defaultValue: ""))
            .Attribute(BlockAttributeDefinition.Text("aspectRatio", defaultValue: "auto"))
            .Attribute(BlockAttributeDefinition.Text("width", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("height", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Enum("scale", ["cover", "contain", "fill"]) with { Default = null })
            .Attribute(BlockAttributeDefinition.WholeNumber("dimRatio", defaultValue: 0, min: 0, max: 100))
            .Attribute(BlockAttributeDefinition.Text("overlayColor", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("customOverlayColor", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("gradient", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("customGradient", defaultValue: null))
            .Attribute(BlockAttributeDefinition.List("duotone", BlockAttributeType.Text) with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("duotonePreset", defaultValue: null))
            .Content(BlockContent.None)
            .UsesContext(PostContext)
            .Supports(new BlockSupports
            {
                Anchor = true,
                Align = AllAligns,
                Padding = true,
                Margin = ["top", "bottom", "left", "right"],
            })
            .RenderWith<PostFeaturedImageBlock>());

        registry.AddCore("core/post-author", b => b
            .Version(2).Migrate(static (attrs, _) =>
            {
                if (!attrs.ContainsKey("showAvatar"))
                    attrs["showAvatar"] = System.Text.Json.Nodes.JsonValue.Create(false);
                return attrs;
            })
            .Title(I18n.Mark("PostLeafSettings.AuthorDeprecated"))
            .Description(I18n.Mark("PostLeafSettings.AuthorDeprecatedDescription")).Category(BlockCategories.Theme).Icon("user")
            .Attribute(BlockAttributeDefinition.Text("prefix", I18n.Mark("AccountPage.Prefix")))
            .Attribute(BlockAttributeDefinition.Boolean("isLink", I18n.Mark("CoreBlocks.LinkToAuthorArchive")))
            .Attribute(BlockAttributeDefinition.WholeNumber("avatarSize", defaultValue: 48, min: 1, max: 512))
            .Attribute(BlockAttributeDefinition.Boolean("showAvatar", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("showBio"))
            .Attribute(BlockAttributeDefinition.RichText("byline") with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("linkTarget", defaultValue: "_self"))
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Attribute(BlockAttributeDefinition.List("duotone", BlockAttributeType.Text) with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("duotonePreset", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .Supports(Typography with { Inserter = false })
            .Content(BlockContent.None)
            .UsesContext(PostContext)
            .RenderWith<PostAuthorBlock>());

        registry.AddCore("core/post-author-name", b => b
            .Title(I18n.Mark("PostAuthorName.Title")).Description(I18n.Mark("PostAuthorName.Description"))
            .Category(BlockCategories.Theme).Icon("post-author")
            .Attribute(BlockAttributeDefinition.Boolean("isLink", I18n.Mark("CoreBlocks.LinkToAuthorArchive")))
            .Attribute(BlockAttributeDefinition.Text("linkTarget", defaultValue: "_self"))
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .Content(BlockContent.None).UsesContext(PostContext)
            .RenderWith<PostAuthorNameBlock>());

        registry.AddCore("core/navigation", b => b
            .Title(I18n.Mark("CommandPalette.Navigation")).Category(BlockCategories.Theme).Icon("menu")
            .Attribute(BlockAttributeDefinition.Record("layout", I18n.Mark("LayoutPanel.Layout")) with { Default = JsonSerializer.SerializeToElement(new { type = "flex" }) })
            .Attribute(BlockAttributeDefinition.Text("ariaLabel", I18n.Mark("MenuItemRows.NavigationLabel"), defaultValue: null))
            .Attribute(BlockAttributeDefinition.Boolean("showSubmenuIcon", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Enum("submenuVisibility", ["hover", "click", "always"], defaultValue: "hover"))
            .Attribute(BlockAttributeDefinition.Boolean("openSubmenusOnClick") with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("overlay", I18n.Mark("Navigation.OverlayTemplate"), defaultValue: null))
            .Attribute(BlockAttributeDefinition.Enum("overlayMenu", ["never", "mobile", "always"], I18n.Mark("Navigation.OverlayVisibility"), "mobile"))
            .Attribute(BlockAttributeDefinition.Color("overlayTextColor"))
            .Attribute(BlockAttributeDefinition.Text("customOverlayTextColor", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Color("overlayBackgroundColor"))
            .Attribute(BlockAttributeDefinition.Text("customOverlayBackgroundColor", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Boolean("hasIcon", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Enum("icon", ["handle", "menu"], defaultValue: "handle"))
            .Attribute(BlockAttributeDefinition.Number("maxNestingLevel", defaultValue: 5))
            .Attribute(BlockAttributeDefinition.WholeNumber("ref", min: 0))
            .Content(BlockContent.Blocks("core/navigation-link", "core/navigation-submenu", "core/page-list", "core/home-link",
                "core/buttons", "core/search", "core/social-links", "core/spacer", "core/icon", "core/site-title", "core/site-logo", "core/loginout"))
            .RendersChildren()
            .Supports(Typography with { Anchor = true, Layout = true })
            .RenderWith<NavigationBlock>());
        registry.AddCore("core/navigation-link", b => NavigationItem(b, submenu: false));
        registry.AddCore("core/navigation-submenu", b => NavigationItem(b, submenu: true));
        registry.AddCore("core/home-link", b => b
            .Title(I18n.Mark("HomeLink.Title")).Description(I18n.Mark("HomeLink.Description"))
            .Category(BlockCategories.Design).Icon("link").Parent("core/navigation")
            .Attribute(BlockAttributeDefinition.RichText("label", I18n.Mark("Catalog.Text")))
            .Attribute(BlockAttributeDefinition.RichText("description", I18n.Mark("MenuEditor.Description")))
            .Attribute(BlockAttributeDefinition.Boolean("opensInNewTab", I18n.Mark("ImageLink.OpenInNewWindow")))
            .Content(BlockContent.Inline("label"))
            .Supports(Typography with { Anchor = true, BackgroundColor = false, TextColor = false, Padding = false, Margin = [] })
            .RenderWith<NavigationItemBlock>());
        registry.AddCore("core/navigation-overlay-close", b => b
            .Title(I18n.Mark("Navigation.OverlayCloseBlock")).Category(BlockCategories.Design).Icon("close")
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .Description(I18n.Mark("Navigation.OverlayCloseDescription"))
            .Attribute(BlockAttributeDefinition.Enum("displayMode", ["icon", "text", "both"], I18n.Mark("Navigation.OverlayCloseDisplay"), "icon"))
            .Attribute(BlockAttributeDefinition.RichText("text", I18n.Mark("Elements.Text")))
            .Content(BlockContent.Inline("text")).Supports(Typography).RenderWith<NavigationOverlayCloseBlock>());
        registry.AddCore("core/site-title", b => SiteIdentity(b, title: true));
        registry.AddCore("core/site-tagline", b => SiteIdentity(b, title: false));
        registry.AddCore("core/spacer", b => b
            .Title(I18n.Mark("Spacer.Title")).Description(I18n.Mark("Spacer.Description")).Category(BlockCategories.Design).Icon("resize-corner-ne")
            .Attribute(BlockAttributeDefinition.Text("height", I18n.Mark("MediaImageEdit.Height"), "100px"))
            .Attribute(BlockAttributeDefinition.Text("width", I18n.Mark("Common.Width"), defaultValue: null))
            .Supports(new BlockSupports { Anchor = true, Margin = ["top", "bottom"] })
            .Content(BlockContent.None).RenderWith<SpacerBlock>());

        registry.AddCore("core/site-logo", b => b
            .Title(I18n.Mark("SiteLogo.Title")).Category(BlockCategories.Theme).Icon("site-logo")
            .Description(I18n.Mark("SiteLogo.Description"))
            .Attribute(BlockAttributeDefinition.WholeNumber("width", I18n.Mark("Labels.Width"), min: 1))
            .Attribute(BlockAttributeDefinition.Boolean("isLink", I18n.Mark("SiteIdentity.LinkToHome"), true))
            .Attribute(BlockAttributeDefinition.Text("linkTarget", defaultValue: "_self"))
            .Attribute(BlockAttributeDefinition.Boolean("shouldSyncIcon") with { Default = null })
            .Attribute(BlockAttributeDefinition.List("duotone", BlockAttributeType.Text) with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("duotonePreset", defaultValue: null))
            .Supports(new BlockSupports { Anchor = true, Align = TextAligns, Padding = true, Margin = ["top", "right", "bottom", "left"] })
            .Content(BlockContent.None).RenderWith<SiteLogoBlock>());

        registry.AddCore("core/page-list", b => b
            .Title(I18n.Mark("PageList.Title")).Category(BlockCategories.Widgets).Icon("pages")
            .Description(I18n.Mark("PageList.Description"))
            .Attribute(BlockAttributeDefinition.WholeNumber("parentPageID", defaultValue: 0, min: -1))
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .TextAppearance().Supports(Typography with { Anchor = true })
            .Content(BlockContent.None).RenderWith<PageListBlock>());

        registry.AddCore("core/categories", b => b
            .Title(I18n.Mark("TermsList.Title")).Category(BlockCategories.Widgets).Icon("category")
            .Description(I18n.Mark("TermsList.Description"))
            .Variation("terms", I18n.Mark("TermsList.Title"), new { taxonomy = "tag" }, "category")
            .DefaultVariation("categories", I18n.Mark("TermsList.Categories"), new { taxonomy = "category" }, "category", I18n.Mark("TermsList.CategoriesDescription"))
            .Attribute(BlockAttributeDefinition.Text("taxonomy", defaultValue: "category", maxLength: 64))
            .Attribute(BlockAttributeDefinition.Boolean("displayAsDropdown", defaultValue: false))
            .Attribute(BlockAttributeDefinition.Boolean("showHierarchy", defaultValue: false))
            .Attribute(BlockAttributeDefinition.Boolean("showPostCounts", defaultValue: false))
            .Attribute(BlockAttributeDefinition.Boolean("showOnlyTopLevel", defaultValue: false))
            .Attribute(BlockAttributeDefinition.Boolean("showEmpty", defaultValue: false))
            .Attribute(BlockAttributeDefinition.RichText("label", I18n.Mark("TermsList.LabelText")))
            .Attribute(BlockAttributeDefinition.Boolean("showLabel", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .TextAppearance().Supports(Typography with { Anchor = true, Align = AllAligns })
            .Content(BlockContent.None).RenderWith<CategoriesBlock>());

        registry.AddCore("core/latest-posts", b => b
            .Title(I18n.Mark("LatestPosts.Title")).Description(I18n.Mark("LatestPosts.Description"))
            .Category(BlockCategories.Widgets).Icon("post-list")
            .Attribute(BlockAttributeDefinition.List("categories", BlockAttributeType.Record) with { Default = null })
            .Attribute(BlockAttributeDefinition.Number("selectedAuthor"))
            .Attribute(BlockAttributeDefinition.WholeNumber("postsToShow", defaultValue: 5, min: 1, max: 100))
            .Attribute(BlockAttributeDefinition.Boolean("displayPostContent", defaultValue: false))
            .Attribute(BlockAttributeDefinition.Enum("displayPostContentRadio", ["excerpt", "full_post"], defaultValue: "excerpt"))
            .Attribute(BlockAttributeDefinition.WholeNumber("excerptLength", defaultValue: 55, min: 10, max: 100))
            .Attribute(BlockAttributeDefinition.Boolean("displayAuthor", defaultValue: false))
            .Attribute(BlockAttributeDefinition.Boolean("displayPostDate", defaultValue: false))
            .Attribute(BlockAttributeDefinition.Enum("order", ["asc", "desc"], defaultValue: "desc"))
            .Attribute(BlockAttributeDefinition.Enum("orderBy", ["date", "title"], defaultValue: "date"))
            .Attribute(BlockAttributeDefinition.Boolean("displayFeaturedImage", defaultValue: false))
            .Attribute(BlockAttributeDefinition.Enum("featuredImageAlign", TextAligns) with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("featuredImageSizeSlug", defaultValue: "thumbnail", maxLength: 64))
            .Attribute(BlockAttributeDefinition.Number("featuredImageSizeWidth", min: 0, max: 10000))
            .Attribute(BlockAttributeDefinition.Number("featuredImageSizeHeight", min: 0, max: 10000))
            .Attribute(BlockAttributeDefinition.Boolean("addLinkToFeaturedImage", defaultValue: false))
            .Attribute(BlockAttributeDefinition.Record("layout"))
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .TextAppearance().Supports(Typography with { Anchor = true, Align = AllAligns, Layout = true, BlockGap = true })
            .Content(BlockContent.None).RenderWith<LatestPostsBlock>());

        registry.AddCore("core/terms-query", b => b
            .Title(I18n.Mark("TermsQuery.Title")).Category(BlockCategories.Theme).Icon("category")
            .Attribute(BlockAttributeDefinition.Record("termQuery") with { Default = JsonSerializer.SerializeToElement(new TermsQuerySettings(), BlockRenderer.JsonOptions) })
            .Attribute(BlockAttributeDefinition.Enum("tagName", ["div", "main", "section", "aside"], I18n.Mark("QueryPanel.Tag"), "div"))
            .Content(BlockContent.Blocks()).Supports(new BlockSupports { Anchor = true, Align = WideAligns, Layout = true })
            .ProvidesContext(BlockContextKeys.TermQuery).UsesContext("templateSlug").RendersChildren().RenderWith<TermsQueryBlock>());

        registry.AddCore("core/term-template", b => b
            .Title(I18n.Mark("TermsQuery.Template")).Category(BlockCategories.Theme).Icon("category")
            .Attribute(BlockAttributeDefinition.Record("layout"))
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .TextAppearance().Content(BlockContent.Blocks()).Ancestor("core/terms-query")
            .Supports(Typography with { Anchor = true, Align = WideAligns, Layout = true, BlockGap = true })
            .UsesContext(BlockContextKeys.TermQuery).ProvidesContext(BlockContextKeys.TermId, BlockContextKeys.Taxonomy)
            .RendersChildren().RenderWith<TermTemplateBlock>());

        registry.AddCore("core/term-name", b => b
            .Title(I18n.Mark("TermsQuery.Name")).Category(BlockCategories.Theme).Icon("heading")
            .Attribute(BlockAttributeDefinition.WholeNumber("level", I18n.Mark("Common.Level"), 0, 0, 6))
            .Attribute(BlockAttributeDefinition.List("levelOptions", BlockAttributeType.Number) with { Default = null })
            .Attribute(BlockAttributeDefinition.Boolean("isLink", defaultValue: false))
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .Supports(Typography with { Anchor = true, Align = WideAligns, Margin = [] })
            .UsesContext(BlockContextKeys.TermId, BlockContextKeys.Taxonomy).Content(BlockContent.None).RenderWith<TermNameBlock>());

        registry.AddCore("core/term-count", b => b
            .Title(I18n.Mark("TermsQuery.Count")).Category(BlockCategories.Theme).Icon("category")
            .Attribute(BlockAttributeDefinition.Enum("bracketType", ["none", "round", "square", "curly", "angle"], defaultValue: "round"))
            .TextAppearance().Supports(Typography with { Anchor = true, Margin = [] })
            .UsesContext(BlockContextKeys.TermId, BlockContextKeys.Taxonomy).Content(BlockContent.None).RenderWith<TermCountBlock>());

        registry.AddCore("core/term-description", b => b
            .Title(I18n.Mark("TermsQuery.Description")).Category(BlockCategories.Theme).Icon("paragraph")
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("elements")).Borders()
            .Supports(Typography with { Anchor = true, Align = WideAligns })
            .UsesContext(BlockContextKeys.TermId, BlockContextKeys.Taxonomy).Content(BlockContent.None).RenderWith<TermDescriptionBlock>());

        registry.AddCore("core/tag-cloud", b => b
            .Title(I18n.Mark("TagCloud.Title")).Description(I18n.Mark("TagCloud.Description")).Category(BlockCategories.Widgets).Icon("tag")
            .Attribute(BlockAttributeDefinition.WholeNumber("numberOfTags", defaultValue: 45, min: 1, max: 100))
            .Attribute(BlockAttributeDefinition.Text("taxonomy", defaultValue: "tag"))
            .Attribute(BlockAttributeDefinition.Boolean("showTagCounts", defaultValue: false))
            .Attribute(BlockAttributeDefinition.Text("smallestFontSize", defaultValue: "8pt"))
            .Attribute(BlockAttributeDefinition.Text("largestFontSize", defaultValue: "22pt"))
            .Borders().Supports(new BlockSupports
            {
                Anchor = true,
                Align = AllAligns,
                Padding = true,
                Margin = ["top", "right", "bottom", "left"],
                LineHeight = true,
                FontFamily = true,
                FontWeight = true,
                FontStyle = true,
                TextTransform = true,
                LetterSpacing = true,
            }).Content(BlockContent.None).RenderWith<TagCloudBlock>());

        registry.AddCore("core/post-author-biography", b => b
            .Title(I18n.Mark("PostAuthorBiography.Title")).Description(I18n.Mark("PostAuthorBiography.Description"))
            .Category(BlockCategories.Theme).Icon("post-author")
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .Supports(Typography with { Anchor = true }).Content(BlockContent.None)
            .UsesContext(PostContext).RenderWith<PostAuthorBiographyBlock>());

        registry.AddCore("core/post-terms", b => b
            .Title(I18n.Mark("PostTerms.Title")).Category(BlockCategories.Theme).Icon("post-categories")
            .Attribute(BlockAttributeDefinition.Text("term", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("separator", defaultValue: ", "))
            .Attribute(BlockAttributeDefinition.RichText("prefix") with { Bindable = true })
            .Attribute(BlockAttributeDefinition.RichText("suffix") with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .DefaultVariation("category", I18n.Mark("PostTerms.Categories"), new { term = "category" }, "post-categories")
            .Variation("tag", I18n.Mark("PostTerms.Tags"), new { term = "tag" }, "post-terms")
            .Supports(Typography with { Anchor = true }).Content(BlockContent.None)
            .UsesContext(PostContext).RenderWith<PostTermsBlock>());

        registry.AddCore("core/post-time-to-read", b => b
            .Title(I18n.Mark("PostTimeToRead.Title")).Description(I18n.Mark("PostTimeToRead.Description"))
            .Category(BlockCategories.Theme).Icon("time")
            .Attribute(BlockAttributeDefinition.Boolean("displayAsRange", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Text("displayMode", defaultValue: "time"))
            .Attribute(BlockAttributeDefinition.Number("averageReadingSpeed", defaultValue: 189))
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .TextAppearance().Supports(Typography with { Anchor = true }).Content(BlockContent.None)
            .DefaultVariation("time-to-read", I18n.Mark("PostTimeToRead.TimeTitle"), new { displayMode = "time" }, "time", I18n.Mark("PostTimeToRead.TimeDescription"))
            .Variation("word-count", I18n.Mark("PostTimeToRead.WordCountTitle"), new { displayMode = "words" }, "word-count", I18n.Mark("PostTimeToRead.WordCountDescription"))
            .UsesContext(PostContext).RenderWith<PostTimeToReadBlock>());

        registry.AddCore("core/post-comments-count", b => b
            .Title(I18n.Mark("PostComments.CountTitle")).Description(I18n.Mark("PostComments.CountDescription"))
            .Category(BlockCategories.Theme).Icon("post-comments-count")
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .TextAppearance().Supports(Typography with { Anchor = true }).Content(BlockContent.None)
            .UsesContext(BlockContextKeys.ContentId).RenderWith<PostCommentsCountBlock>());

        registry.AddCore("core/post-comments-link", b => b
            .Title(I18n.Mark("PostComments.LinkTitle")).Description(I18n.Mark("PostComments.LinkDescription"))
            .Category(BlockCategories.Theme).Icon("post-comments-count")
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192)).Borders()
            .Supports(Typography with { Anchor = true, TextColor = false }).Content(BlockContent.None)
            .UsesContext(PostContext).RenderWith<PostCommentsLinkBlock>());

        registry.AddCore("core/post-comments-form", b => b
            .Title(I18n.Mark("PostCommentsForm.Title")).Description(I18n.Mark("PostCommentsForm.Description"))
            .Category(BlockCategories.Theme).Icon("post-comments-form")
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .TextAppearance().Supports(Typography with { Anchor = true, FontFamily = false, TextDecoration = false }).Content(BlockContent.None)
            .UsesContext(PostContext).RenderWith<PostCommentsFormBlock>());

        registry.AddCore("core/post-navigation-link", b => b
            .Title(I18n.Mark("PostNavigation.Title")).Description(I18n.Mark("PostNavigation.Description"))
            .Category(BlockCategories.Theme).Icon("next")
            .Attribute(BlockAttributeDefinition.Text("type", defaultValue: "next"))
            .Attribute(BlockAttributeDefinition.RichText("label", I18n.Mark("PostNavigation.Label")))
            .Attribute(BlockAttributeDefinition.Boolean("showTitle"))
            .Attribute(BlockAttributeDefinition.Boolean("linkLabel"))
            .Attribute(BlockAttributeDefinition.Text("arrow", defaultValue: "none"))
            .Attribute(BlockAttributeDefinition.Text("taxonomy", defaultValue: ""))
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
            .Supports(Typography with { Anchor = true, Padding = false, Margin = [] }).Content(BlockContent.None)
            .Variation("post-previous", I18n.Mark("PostNavigation.PreviousPost"), new { type = "previous" }, "previous", I18n.Mark("PostNavigation.PreviousDescription"))
            .DefaultVariation("post-next", I18n.Mark("PostNavigation.NextPost"), new { type = "next" }, "next", I18n.Mark("PostNavigation.NextDescription"))
            .UsesContext(PostContext).RenderWith<PostNavigationLinkBlock>());

        registry.AddCore("core/query-title", b => b
            .Title(I18n.Mark("QueryTitle.Title")).Description(I18n.Mark("QueryTitle.Description"))
            .Category(BlockCategories.Theme).Icon("title")
            .Attribute(BlockAttributeDefinition.Text("type"))
            .Attribute(BlockAttributeDefinition.WholeNumber("level", defaultValue: 1, min: 0, max: 6))
            .Attribute(BlockAttributeDefinition.List("levelOptions", BlockAttributeType.Number) with { Default = null })
            .Attribute(BlockAttributeDefinition.Boolean("showPrefix", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("showSearchTerm", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns) with { Default = null })
            .TextAppearance(WideAligns).Supports(Typography with { Anchor = true, Align = WideAligns }).Content(BlockContent.None)
            .DefaultVariation("archive-title", I18n.Mark("QueryTitle.ArchiveTitle"), new { type = "archive" }, "title", I18n.Mark("QueryTitle.ArchiveDescription"))
            .Variation("search-title", I18n.Mark("QueryTitle.SearchResultsTitle"), new { type = "search" }, "title", I18n.Mark("QueryTitle.SearchDescription"))
            .Variation("post-type-label", I18n.Mark("QueryTitle.PostTypeTitle"), new { type = "post-type" }, "title", I18n.Mark("QueryTitle.PostTypeDescription"))
            .UsesContext(BlockContextKeys.Query, BlockContextKeys.ContentType).RenderWith<QueryTitleBlock>());

        registry.AddCore("core/loginout", b => b
            .Title(I18n.Mark("Loginout.Title")).Description(I18n.Mark("Loginout.Description"))
            .Keywords(I18n.Mark("Login.LogIn"), I18n.Mark("PostCommentsForm.LogOut"), I18n.Mark("Loginout.FormKeyword"))
            .Category(BlockCategories.Theme).Icon("login")
            .Attribute(BlockAttributeDefinition.Boolean("displayLoginAsForm"))
            .Attribute(BlockAttributeDefinition.Boolean("redirectToCurrent", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .TextAppearance().Supports(Typography with { Anchor = true, TextColor = false }).Content(BlockContent.None)
            .RenderWith<LoginOutBlock>());

        registry.AddCore("core/avatar", b => b
            .Title(I18n.Mark("Avatar.Title")).Description(I18n.Mark("Avatar.Description"))
            .Category(BlockCategories.Theme).Icon("comment-author-avatar")
            .Attribute(BlockAttributeDefinition.Number("userId") with { Default = null })
            .Attribute(BlockAttributeDefinition.Number("size", defaultValue: 96))
            .Attribute(BlockAttributeDefinition.Boolean("isLink"))
            .Attribute(BlockAttributeDefinition.Text("linkTarget", defaultValue: "_self"))
            .Attribute(BlockAttributeDefinition.List("duotone", BlockAttributeType.Text) with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("duotonePreset", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192)).Borders()
            .Supports(new BlockSupports { Anchor = true, Align = TextAligns, Padding = true, Margin = ["top", "bottom", "left", "right"] }).Content(BlockContent.None)
            .UsesContext(BlockContextKeys.ContentId, BlockContextKeys.ContentType, BlockContextKeys.CommentId).RenderWith<AvatarBlock>());

        registry.AddCore("core/search", b => b
            .Title(I18n.Mark("SearchBlock.Title")).Description(I18n.Mark("SearchBlock.Description"))
            .Keywords(I18n.Mark("SearchBlock.Find"))
            .Category(BlockCategories.Widgets).Icon("search")
            .Attribute(BlockAttributeDefinition.RichText("label") with { Default = null })
            .Attribute(BlockAttributeDefinition.Boolean("showLabel", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Text("placeholder", defaultValue: ""))
            .Attribute(BlockAttributeDefinition.Number("width") with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("widthUnit", defaultValue: null))
            .Attribute(BlockAttributeDefinition.RichText("buttonText") with { Default = null })
            .Attribute(BlockAttributeDefinition.Text("buttonPosition", defaultValue: "button-outside"))
            .Attribute(BlockAttributeDefinition.Boolean("buttonUseIcon"))
            .Attribute(BlockAttributeDefinition.Record("query") with { Default = JsonSerializer.SerializeToElement(new Dictionary<string, string>()) })
            .Attribute(BlockAttributeDefinition.Text("tagName", defaultValue: ""))
            .TextAppearance().Supports(Typography with { Anchor = true, Align = TextAligns, Padding = false })
            .Content(BlockContent.None).RenderWith<SearchBlock>());

        registry.AddCore("core/archives", b => b
            .Title(I18n.Mark("ArchivesBlock.Title")).Description(I18n.Mark("ArchivesBlock.Description"))
            .Category(BlockCategories.Widgets).Icon("archive")
            .Attribute(BlockAttributeDefinition.Boolean("displayAsDropdown"))
            .Attribute(BlockAttributeDefinition.Boolean("showLabel", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("showPostCounts"))
            .Attribute(BlockAttributeDefinition.Text("type", defaultValue: "monthly"))
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .Supports(Typography with { Anchor = true, Align = AllAligns }).Content(BlockContent.None)
            .RenderWith<ArchivesBlock>());

        registry.AddCore("core/calendar", b => b
            .Title(I18n.Mark("CalendarBlock.Title")).Description(I18n.Mark("CalendarBlock.Description"))
            .Category(BlockCategories.Widgets).Icon("calendar")
            .Keywords(I18n.Mark("CalendarBlock.PostsKeyword"), I18n.Mark("CalendarBlock.ArchiveKeyword"))
            .Attribute(BlockAttributeDefinition.WholeNumber("month"))
            .Attribute(BlockAttributeDefinition.WholeNumber("year"))
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .Attribute(BlockAttributeDefinition.Text("customCss", defaultValue: null, maxLength: 8192))
            .Supports(Typography with { Anchor = true, Align = AllAligns, Padding = false, Margin = [], TextDecoration = false })
            .Content(BlockContent.None).RenderWith<CalendarBlock>());

        registry.AddCore("core/breadcrumbs", b => b
            .Title(I18n.Mark("BreadcrumbsBlock.Title")).Description(I18n.Mark("BreadcrumbsBlock.Description"))
            .Category(BlockCategories.Theme).Icon("breadcrumbs")
            .Attribute(BlockAttributeDefinition.Boolean("prefersTaxonomy"))
            .Attribute(BlockAttributeDefinition.Text("separator", defaultValue: "/"))
            .Attribute(BlockAttributeDefinition.Boolean("showHomeItem", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("showCurrentItem", defaultValue: true))
            .Attribute(BlockAttributeDefinition.Boolean("showOnHomePage"))
            .Attribute(BlockAttributeDefinition.Record("elements")).TextAppearance()
            .Supports(Typography with { Anchor = true, Align = WideAligns })
            .Content(BlockContent.None).RenderWith<BreadcrumbsBlock>());
        Comments(registry);
        Rss(registry);
        Social(registry);
        AudioPlaylist(registry);
        Finite(registry);
        File(registry);
        registry.AddCore("core/shortcode", b => b.Title(I18n.Mark("Shortcode.Title")).Description(I18n.Mark("Shortcode.Description"))
            .Category(BlockCategories.Widgets).Icon("shortcode")
            .Attribute(BlockAttributeDefinition.PlainText("text") with { Bindable = false })
            .Supports(new BlockSupports { ClassName = false, Visibility = false })
            .Content(BlockContent.Inline("text")).RenderWith<ShortcodeBlock>());
    }

    private static void SiteIdentity(BlockDefinitionBuilder b, bool title)
    {
        b.Title(title ? I18n.Mark("SetupPage.SiteTitle") : I18n.Mark("SiteIdentity.Tagline")).Category(BlockCategories.Theme)
            .Icon(title ? "heading" : "paragraph")
            .Description(title ? I18n.Mark("SiteIdentity.TitleDescription") : I18n.Mark("SiteIdentity.TaglineDescription"))
            .Attribute(BlockAttributeDefinition.WholeNumber("level", defaultValue: title ? 1 : 0, min: 0, max: 6))
            .Attribute(BlockAttributeDefinition.List("levelOptions", BlockAttributeType.WholeNumber) with { Default = SiteHeadingLevels })
            .Attribute(BlockAttributeDefinition.Enum("textAlign", TextAligns))
            .Attribute(BlockAttributeDefinition.Record("elements"))
            .Supports(Typography with { Anchor = true, Align = WideAligns })
            .Content(BlockContent.None).RenderWith<SiteIdentityBlock>();
        if (title)
        {
            b.Attribute(BlockAttributeDefinition.Boolean("isLink", I18n.Mark("SiteIdentity.LinkToHome"), true))
                .Attribute(BlockAttributeDefinition.Text("linkTarget", defaultValue: "_self"));
        }
    }

    private static void NavigationItem(BlockDefinitionBuilder builder, bool submenu)
    {
        builder.Title(submenu ? I18n.Mark("Navigation.Submenu") : I18n.Mark("MenuEditor.CustomLinks"))
            .Category(BlockCategories.Design).Icon("link")
            .Attribute(BlockAttributeDefinition.RichText("label", I18n.Mark("Catalog.Text")))
            .Attribute(BlockAttributeDefinition.Url("url", I18n.Mark("Linkoptions.URL"), defaultValue: null) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Text("kind", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("entityType", defaultValue: null))
            .Attribute(BlockAttributeDefinition.WholeNumber("targetId", min: 0))
            .Attribute(BlockAttributeDefinition.RichText("description", I18n.Mark("MenuEditor.Description")))
            .Attribute(BlockAttributeDefinition.Text("title", I18n.Mark("Decorations.Title"), defaultValue: null))
            .Attribute(BlockAttributeDefinition.Text("rel", defaultValue: null))
            .Attribute(BlockAttributeDefinition.Boolean("opensInNewTab", I18n.Mark("ImageLink.OpenInNewWindow")))
            .Parent("core/navigation", "core/navigation-submenu")
            .Content(submenu ? BlockContent.TextBlocks("label", "core/navigation-link", "core/navigation-submenu", "core/page-list", "core/home-link", "core/loginout") : BlockContent.Inline("label"))
            .Supports(Typography with { Anchor = true })
            .RenderWith<NavigationItemBlock>();
        if (submenu)
            builder.RendersChildren();
    }

    private static BlockRegistry CreateDefault()
    {
        var registry = new BlockRegistry();
        Register(registry);
        registry.Freeze();
        return registry;
    }
}
