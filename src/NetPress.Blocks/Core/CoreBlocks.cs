using NetPress.Localization;

namespace NetPress.Blocks;

/// <summary>
/// 核心区块的定义：名字、标题、分类、图标、属性 schema、内容模型、supports、渲染器。
/// 全部有 C# 渲染器，由渲染管线按定义分发。
/// 与编辑器侧的镜像 <c>client/editor/src/schema/definitions.ts</c> 形状一致：属性名、缺省值、内容模型、parent 都按它。
/// 由 <see cref="BlockRegistryContributor"/> 在建 Shell 时登记；插件与主题可以在 <c>Plugin.Configure</c> 里 <c>shell.Blocks.Remove</c> 掉不想要的。
/// </summary>
internal static class CoreBlocks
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
        "core/paragraph", "core/heading", "core/list", "core/list-item", "core/quote", "core/code",
        "core/image", "core/gallery", "core/video", "core/embed",
        "core/separator", "core/buttons", "core/button", "core/columns", "core/column", "core/group",
        "core/table", "core/html", "core/freeform", PatternContent.RefBlock,
        "core/query", "core/query-pagination", "core/query-pagination-previous", "core/query-pagination-numbers", "core/query-pagination-next", "core/query-no-results",
        "core/post-template", "core/post-title", "core/post-date", "core/post-excerpt", "core/post-featured-image", "core/post-author",
    ];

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
        registry.Add("core/paragraph", b => b
            .Title(I18n.Mark("段落")).Category(BlockCategories.Text).Icon("paragraph")
            .Description(I18n.Mark("这是文字内容的基本要素，请以此为基础开始撰写。"))
            .Attribute(BlockAttributeDefinition.RichText("text", I18n.Mark("文字")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Enum("align", TextAligns, I18n.Mark("对齐"), "left"))
            .Attribute(BlockAttributeDefinition.Boolean("dropCap", I18n.Mark("首字下沉")))
            .Content(BlockContent.Inline("text"))
            .Supports(Typography)
            .RenderWith<ParagraphBlock>());

        registry.Add("core/heading", b => b
            .Title(I18n.Mark("标题")).Category(BlockCategories.Text).Icon("heading")
            .Description(I18n.Mark("介绍新章节并组织内容，以帮助访问者和搜索引擎了解您的内容结构。"))
            .Attribute(BlockAttributeDefinition.RichText("text", I18n.Mark("文字")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.WholeNumber("level", I18n.Mark("级别"), 2, 1, 6))
            .Attribute(BlockAttributeDefinition.Enum("align", TextAligns, I18n.Mark("对齐"), "left"))
            .Content(BlockContent.Inline("text"))
            .Supports(Typography with { Anchor = true })
            .RenderWith<HeadingBlock>());

        registry.Add("core/list", b => b
            .Title(I18n.Mark("列表")).Category(BlockCategories.Text).Icon("list")
            .Description(I18n.Mark("以特定顺序显示的有组织项目集合。"))
            .Attribute(BlockAttributeDefinition.Boolean("ordered", I18n.Mark("有序")))
            .Attribute(BlockAttributeDefinition.WholeNumber("start", I18n.Mark("起始"), 1, 0))
            .Content(BlockContent.Blocks("core/list-item"))
            .Supports(Typography)
            .RenderWith<ListBlock>());

        registry.Add("core/list-item", b => b
            .Title(I18n.Mark("列表项")).Category(BlockCategories.Text).Icon("list")
            .Description(I18n.Mark("列表中的单个项目。"))
            .Attribute(BlockAttributeDefinition.RichText("text", I18n.Mark("文字")))
            .Content(BlockContent.TextBlocks("text", "core/list"))
            .Parent("core/list")
            .Supports(Typography)
            .RenderWith<ListItemBlock>());

        registry.Add("core/quote", b => b
            .Title(I18n.Mark("引用")).Category(BlockCategories.Text).Icon("quote")
            .Description(I18n.Mark("给引文提供视觉强调。「在引用其他人时我们也加强了自己的论述。」——胡里奥·科塔萨尔"))
            .Attribute(BlockAttributeDefinition.RichText("text", I18n.Mark("文字")))
            .Attribute(BlockAttributeDefinition.RichText("citation", I18n.Mark("出处")))
            .Content(BlockContent.TextBlocks("text", "core/paragraph", "core/list"))
            .Supports(new BlockSupports { Align = AllAligns })
            .RenderWith<QuoteBlock>());

        // 代码的 text 在编辑器镜像里是 string；服务端声明成 richtext 才满足「内容属性必须是 richtext」这条注册表规则，
        // 但它既不清洗也不原样输出——用 PlainText 声明（Plain = true），保存时不按白名单清洗、渲染时整段 HTML 编码（见 CodeBlock）。
        registry.Add("core/code", b => b
            .Title(I18n.Mark("代码")).Category(BlockCategories.Text).Icon("code")
            .Description(I18n.Mark("显示符合间距和制表符的代码片段。"))
            .Attribute(BlockAttributeDefinition.PlainText("text", I18n.Mark("代码")))
            .Attribute(BlockAttributeDefinition.Text("language", I18n.Mark("语言")))
            .Content(BlockContent.Inline("text"))
            .RenderWith<CodeBlock>());

        registry.Add("core/image", b => b
            .Title(I18n.Mark("图片")).Category(BlockCategories.Media).Icon("media")
            .Description(I18n.Mark("插入图片用于视觉说明。"))
            .Attribute(BlockAttributeDefinition.Media("media", I18n.Mark("媒体")))
            .Attribute(BlockAttributeDefinition.Url("src", I18n.Mark("地址")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Text("alt", I18n.Mark("替代文本")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.RichText("caption", I18n.Mark("说明")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.WholeNumber("width", I18n.Mark("宽")))
            .Attribute(BlockAttributeDefinition.WholeNumber("height", I18n.Mark("高")))
            .Attribute(BlockAttributeDefinition.Enum("align", ImageAligns, I18n.Mark("对齐"), "none"))
            .Attribute(BlockAttributeDefinition.Url("link", I18n.Mark("链接")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Enum("size", ImageSizeNames, I18n.Mark("尺寸"), "full"))
            .Content(BlockContent.None)
            .Supports(new BlockSupports { Align = AllAligns, Anchor = true })
            .RenderWith<ImageBlock>());

        registry.Add("core/gallery", b => b
            .Title(I18n.Mark("图库")).Category(BlockCategories.Media).Icon("gallery")
            .Description(I18n.Mark("在相册中展示多张图片。"))
            .Attribute(BlockAttributeDefinition.List("items", BlockAttributeType.Media, I18n.Mark("媒体")))
            .Attribute(BlockAttributeDefinition.WholeNumber("columns", I18n.Mark("列数"), 3, 1, 8))
            .Attribute(BlockAttributeDefinition.RichText("caption", I18n.Mark("说明")))
            .Content(BlockContent.None)
            .RenderWith<GalleryBlock>());

        registry.Add("core/video", b => b
            .Title(I18n.Mark("视频")).Category(BlockCategories.Media).Icon("video")
            .Description(I18n.Mark("嵌入您媒体库中的视频或上传新的视频。"))
            .Attribute(BlockAttributeDefinition.Media("media", I18n.Mark("媒体")))
            .Attribute(BlockAttributeDefinition.Url("src", I18n.Mark("地址")))
            .Attribute(BlockAttributeDefinition.Url("poster", I18n.Mark("封面")))
            .Attribute(BlockAttributeDefinition.Boolean("autoplay", I18n.Mark("自动播放")))
            .Attribute(BlockAttributeDefinition.Boolean("loop", I18n.Mark("循环")))
            .Attribute(BlockAttributeDefinition.Boolean("muted", I18n.Mark("静音")))
            .Attribute(BlockAttributeDefinition.Boolean("controls", I18n.Mark("显示控件"), defaultValue: true))
            .Content(BlockContent.None)
            .RenderWith<VideoBlock>());

        // 存储里只留地址与提供者名：嵌入的 HTML 每次按 IEmbedResolver 的白名单重新生成，
        // 所以没有「嵌入代码」属性——存下来的 HTML 既不可信，也会随提供者改版过期
        registry.Add("core/embed", b => b
            .Title(I18n.Mark("嵌入")).Category(BlockCategories.Embed).Icon("embed")
            .Description(I18n.Mark("添加可显示 Twitter 、 YouTube 等站点嵌入内容的区块。"))
            .Attribute(BlockAttributeDefinition.Url("url", I18n.Mark("地址")))
            .Attribute(BlockAttributeDefinition.Text("provider", I18n.Mark("来源")))
            .Content(BlockContent.None)
            .RenderWith<EmbedBlock>());

        registry.Add("core/separator", b => b
            .Title(I18n.Mark("分隔符")).Category(BlockCategories.Design).Icon("divider")
            .Description(I18n.Mark("用水平分隔符在点子或章节之间创造分隔符。"))
            .Content(BlockContent.None)
            .RenderWith<SeparatorBlock>());

        registry.Add("core/buttons", b => b
            .Title(I18n.Mark("多个按钮")).Category(BlockCategories.Design).Icon("button")
            .Description(I18n.Mark("使用一组按钮式的链接来提示访客进行操作。"))
            .Content(BlockContent.Blocks("core/button"))
            .RenderWith<ButtonsBlock>());

        registry.Add("core/button", b => b
            .Title(I18n.Mark("按钮")).Category(BlockCategories.Design).Icon("button")
            .Description(I18n.Mark("通过按钮式的链接来提示访客进行操作。"))
            .Attribute(BlockAttributeDefinition.RichText("text", I18n.Mark("文字")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Url("url", I18n.Mark("地址")) with { Bindable = true })
            .Attribute(BlockAttributeDefinition.Enum("target", ["_self", "_blank"], I18n.Mark("打开方式"), "_self"))
            .Attribute(BlockAttributeDefinition.Text("style", I18n.Mark("样式")))
            .Content(BlockContent.Inline("text"))
            .Parent("core/buttons")
            .RenderWith<ButtonBlock>());

        registry.Add("core/columns", b => b
            .Title(I18n.Mark("栏目")).Category(BlockCategories.Design).Icon("columns")
            .Description(I18n.Mark("在多列中显示内容，并在每列中添加区块。"))
            .Attribute(BlockAttributeDefinition.Enum("verticalAlign", ["top", "center", "bottom"], I18n.Mark("垂直对齐"), "top"))
            .Content(BlockContent.Blocks("core/column"))
            .Supports(new BlockSupports { Align = WideAligns, TemplateLock = true })
            .RenderWith<ColumnsBlock>());

        registry.Add("core/column", b => b
            .Title(I18n.Mark("栏目")).Category(BlockCategories.Design).Icon("columns")
            .Description(I18n.Mark("多栏区块中的一栏。"))
            .Attribute(BlockAttributeDefinition.Text("width", I18n.Mark("宽度")))
            .Content(BlockContent.Blocks())
            .Parent("core/columns")
            .Supports(new BlockSupports { TemplateLock = true })
            .RenderWith<ColumnBlock>());

        registry.Add("core/group", b => b
            .Title(I18n.Mark("组")).Category(BlockCategories.Design).Icon("package")
            .Description(I18n.Mark("在布局容器里收集区块。"))
            .Attribute(BlockAttributeDefinition.Enum("tagName", ["div", "section", "aside", "header", "footer"], I18n.Mark("标签"), "div"))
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
                BlockGap = true,
                Anchor = true,
                TemplateLock = true,
            })
            .RenderWith<GroupBlock>());

        // rows 是「对象元素的数组」，每个元素的形状固定为 { "cells": [richtext, …] }：属性类型系统的 items 只能写一层，
        // 表达不了「数组的数组」，所以用这个约定代替嵌套类型——BlockSanitizer 按「数组 + 对象元素」认出表格型属性，
        // 清洗每格的行内富文本（见 TableBlock 的注释）
        registry.Add("core/table", b => b
            .Title(I18n.Mark("表格")).Category(BlockCategories.Text).Icon("table")
            .Description(I18n.Mark("在行和列中创建结构化内容以显示信息。"))
            .Attribute(BlockAttributeDefinition.List("rows", BlockAttributeType.Record, I18n.Mark("行")))
            .Attribute(BlockAttributeDefinition.Boolean("hasHeader", I18n.Mark("有表头")))
            .Attribute(BlockAttributeDefinition.RichText("caption", I18n.Mark("说明")))
            .Content(BlockContent.None)
            .RenderWith<TableBlock>());

        registry.Add("core/html", b => b
            .Title(I18n.Mark("自定义 HTML")).Category(BlockCategories.Text).Icon("code")
            .Description(I18n.Mark("添加自定义 HTML 代码并在编辑时进行预览。"))
            .Attribute(BlockAttributeDefinition.Text("html", "HTML"))
            .Content(BlockContent.None)
            .RenderWith<HtmlBlock>());

        // 经典：经典编辑器（默认的编辑方式，照 WordPress）存下的整段 HTML；渲染时自动分段
        registry.Add("core/freeform", b => b
            .Title(I18n.Mark("经典")).Category(BlockCategories.Text).Icon("posts")
            .Attribute(BlockAttributeDefinition.Text("html", "HTML"))
            .Content(BlockContent.None)
            .RenderWith<FreeformBlock>());

        // 同步样板的引用（WordPress 的 core/block）：只由插入器的「样板」页签与「创建样板」插入，所以不进区块列表；
        // 属性只有样板的内容 ID，渲染时现读样板，改一处处处变
        registry.Add(PatternContent.RefBlock, b => b
            .Title(I18n.Mark("同步样板")).Category(BlockCategories.Design).Icon("layout")
            .Description(I18n.Mark("引用一个同步样板：样板改了，用到它的地方一起变。"))
            .Keywords(I18n.Mark("样板"), I18n.Mark("同步"), "pattern")
            .Attribute(BlockAttributeDefinition.WholeNumber("ref", I18n.Mark("样板"), min: 1))
            .Content(BlockContent.None)
            .Supports(new BlockSupports { ClassName = false, Inserter = false })
            .RenderWith<PatternRefBlock>());

        // 查询循环（WordPress 的 core/query）：查询条件摊平成属性；自己渲染子区块，把组好的查询作为上下文 query 交下去
        registry.Add("core/query", b => b
            .Title(I18n.Mark("循环查询")).Category(BlockCategories.Theme).Icon("loop")
            .Description(I18n.Mark("一个可以根据不同的查询参数和视觉配置来显示文章类型的高级区块。"))
            .Keywords(I18n.Mark("查询"), I18n.Mark("循环"), I18n.Mark("文章列表"), "query")
            .Attribute(BlockAttributeDefinition.Text("postType", I18n.Mark("内容类型"), "post"))
            .Attribute(BlockAttributeDefinition.WholeNumber("perPage", I18n.Mark("每页几篇"), 10, 1, 100))
            .Attribute(BlockAttributeDefinition.WholeNumber("offset", I18n.Mark("偏移"), 0, 0))
            .Attribute(BlockAttributeDefinition.WholeNumber("pages", I18n.Mark("要显示的最大页面数"), 0, 0))
            .Attribute(BlockAttributeDefinition.Text("taxonomy", I18n.Mark("按分类法筛")))
            .Attribute(BlockAttributeDefinition.Text("terms", I18n.Mark("术语（slug，逗号分隔）")))
            .Attribute(BlockAttributeDefinition.List("termFilters", BlockAttributeType.Record, I18n.Mark("分类法")))
            .Attribute(BlockAttributeDefinition.WholeNumber("author", I18n.Mark("作者 ID"), min: 1))
            .Attribute(BlockAttributeDefinition.Text("search", I18n.Mark("搜索词")))
            .Attribute(BlockAttributeDefinition.Enum("orderBy", QueryOrderBy, I18n.Mark("排序"), "date"))
            .Attribute(BlockAttributeDefinition.Enum("order", ["desc", "asc"], I18n.Mark("方向"), "desc"))
            .Attribute(BlockAttributeDefinition.Enum("sticky", ["", "ignore", "exclude", "only"], I18n.Mark("置顶"), ""))
            .Attribute(BlockAttributeDefinition.Boolean("inherit", I18n.Mark("沿用页面的主查询")))
            .Attribute(BlockAttributeDefinition.Boolean("excludeCurrent", I18n.Mark("不列当前内容")))
            .Attribute(BlockAttributeDefinition.Enum("tagName", ["div", "section", "main", "aside"], I18n.Mark("标签"), "div"))
            .Content(BlockContent.Blocks())
            .ProvidesContext(BlockContextKeys.Query)
            .Supports(new BlockSupports { Align = WideAligns, Anchor = true })
            .RendersChildren()
            .RenderWith<QueryBlock>());

        registry.Add("core/query-pagination", b => b
            .Title(I18n.Mark("分页")).Category(BlockCategories.Theme).Icon("query-pagination")
            .Description(I18n.Mark("如果适用，显示下一组 / 上一组文章的分页导航。"))
            .Attribute(BlockAttributeDefinition.Enum("paginationArrow", ["none", "arrow", "chevron"], I18n.Mark("箭"), "none"))
            .Attribute(BlockAttributeDefinition.Boolean("showLabel", I18n.Mark("显示标签文本"), true))
            .Content(BlockContent.Blocks("core/query-pagination-previous", "core/query-pagination-numbers", "core/query-pagination-next"))
            .Parent("core/query")
            .UsesContext(BlockContextKeys.Query)
            .Supports(new BlockSupports { Align = WideAligns, BackgroundColor = true, TextColor = true, Anchor = true })
            .RendersChildren()
            .RenderWith<QueryPaginationBlock>());

        registry.Add("core/query-pagination-previous", b => b
            .Title(I18n.Mark("上一页")).Category(BlockCategories.Theme).Icon("query-pagination-previous")
            .Description(I18n.Mark("显示「上一篇文章」的页面链接。"))
            .Attribute(BlockAttributeDefinition.RichText("label", I18n.Mark("上一页链接")))
            .Content(BlockContent.Inline("label"))
            .Parent("core/query-pagination")
            .UsesContext(BlockContextKeys.Query)
            .Supports(new BlockSupports { BackgroundColor = true, TextColor = true })
            .RenderWith<QueryPaginationLinkBlock>());

        registry.Add("core/query-pagination-numbers", b => b
            .Title(I18n.Mark("页码")).Category(BlockCategories.Theme).Icon("query-pagination-numbers")
            .Description(I18n.Mark("显示分页的页码列表"))
            .Attribute(BlockAttributeDefinition.WholeNumber("midSize", I18n.Mark("链接数"), 2, 0, 5))
            .Content(BlockContent.None)
            .Parent("core/query-pagination")
            .UsesContext(BlockContextKeys.Query)
            .Supports(new BlockSupports { BackgroundColor = true, TextColor = true })
            .RenderWith<QueryPaginationNumbersBlock>());

        registry.Add("core/query-pagination-next", b => b
            .Title(I18n.Mark("下一页")).Category(BlockCategories.Theme).Icon("query-pagination-next")
            .Description(I18n.Mark("显示「下一篇文章」的页面链接。"))
            .Attribute(BlockAttributeDefinition.RichText("label", I18n.Mark("下一页链接")))
            .Content(BlockContent.Inline("label"))
            .Parent("core/query-pagination")
            .UsesContext(BlockContextKeys.Query)
            .Supports(new BlockSupports { BackgroundColor = true, TextColor = true })
            .RenderWith<QueryPaginationLinkBlock>());

        registry.Add("core/query-no-results", b => b
            .Title(I18n.Mark("无结果")).Category(BlockCategories.Theme).Icon("loop")
            .Description(I18n.Mark("包含在没有找到查询结果的时候用于渲染内容的区块元素。"))
            .Content(BlockContent.Blocks())
            .Parent("core/query")
            .UsesContext(BlockContextKeys.Query)
            .Supports(new BlockSupports { BackgroundColor = true, TextColor = true, Anchor = true })
            .RendersChildren()
            .RenderWith<QueryNoResultsBlock>());

        registry.Add("core/post-template", b => b
            .Title(I18n.Mark("文章模板")).Category(BlockCategories.Theme).Icon("posts")
            .Description(I18n.Mark("包含用于呈现文章的区块元素，如标题、日期、特色图片、内容或摘要等。"))
            .Content(BlockContent.Blocks())
            .Parent("core/query")
            .UsesContext(BlockContextKeys.Query)
            .ProvidesContext(PostContext)
            .RendersChildren()
            .RenderWith<PostTemplateBlock>());

        registry.Add("core/post-title", b => b
            .Title(I18n.Mark("标题")).Category(BlockCategories.Theme).Icon("heading")
            .Description(I18n.Mark("显示文章、页面或任何其他内容类型的标题。"))
            .Attribute(BlockAttributeDefinition.WholeNumber("level", I18n.Mark("级别"), 2, 0, 6))
            .Attribute(BlockAttributeDefinition.Boolean("isLink", I18n.Mark("链到这篇")))
            .Content(BlockContent.None)
            .UsesContext(PostContext)
            .Supports(new BlockSupports { TextColor = true, Anchor = true })
            .RenderWith<PostTitleBlock>());

        registry.Add("core/post-date", b => b
            .Title(I18n.Mark("日期")).Category(BlockCategories.Theme).Icon("calendar")
            .Description(I18n.Mark("显示自定义日期。"))
            .Attribute(BlockAttributeDefinition.Text("format", I18n.Mark("日期格式（空为站点设置）")))
            .Attribute(BlockAttributeDefinition.Enum("displayType", ["date", "modified"], I18n.Mark("显示"), "date"))
            .Attribute(BlockAttributeDefinition.Boolean("isLink", I18n.Mark("链到这篇")))
            .Content(BlockContent.None)
            .UsesContext(PostContext)
            .RenderWith<PostDateBlock>());

        registry.Add("core/post-excerpt", b => b
            .Title(I18n.Mark("摘要")).Category(BlockCategories.Theme).Icon("paragraph")
            .Description(I18n.Mark("显示文章的摘要。"))
            .Attribute(BlockAttributeDefinition.WholeNumber("length", I18n.Mark("截取字数"), 120, 1, 1000))
            .Attribute(BlockAttributeDefinition.Text("moreText", I18n.Mark("「阅读更多」文字")))
            .Content(BlockContent.None)
            .UsesContext(PostContext)
            .RenderWith<PostExcerptBlock>());

        registry.Add("core/post-featured-image", b => b
            .Title(I18n.Mark("文章特色图片")).Category(BlockCategories.Theme).Icon("media")
            .Description(I18n.Mark("显示文章的特色图片。"))
            .Attribute(BlockAttributeDefinition.Enum("size", ImageSizeNames, I18n.Mark("尺寸"), "large"))
            .Attribute(BlockAttributeDefinition.Boolean("isLink", I18n.Mark("链到这篇")))
            .Content(BlockContent.None)
            .UsesContext(PostContext)
            .Supports(new BlockSupports { Align = WideAligns })
            .RenderWith<PostFeaturedImageBlock>());

        registry.Add("core/post-author", b => b
            .Title(I18n.Mark("作者")).Category(BlockCategories.Theme).Icon("user")
            .Attribute(BlockAttributeDefinition.Text("prefix", I18n.Mark("前缀")))
            .Attribute(BlockAttributeDefinition.Boolean("isLink", I18n.Mark("链到作者归档")))
            .Content(BlockContent.None)
            .UsesContext(PostContext)
            .RenderWith<PostAuthorBlock>());
    }

    private static BlockRegistry CreateDefault()
    {
        var registry = new BlockRegistry();
        Register(registry);
        registry.Freeze();
        return registry;
    }
}
