namespace NetPress.Blocks;

/// <summary>
/// 核心区块的定义（第一期 18 个，见 38 的决定 6；42 第 2 周加了同步样板的引用 <c>core/pattern-ref</c>）：名字、标题、分类、图标、属性 schema、内容模型、supports、渲染器。
/// 18 个全部有 C# 渲染器（<see cref="BlockRenderer{TAttrs}"/> 的子类），由渲染管线按定义分发。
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

    /// <summary>核心区块名（登记顺序，也是插入器里的顺序）。</summary>
    internal static IReadOnlyList<string> Names { get; } =
    [
        "core/paragraph", "core/heading", "core/list", "core/list-item", "core/quote", "core/code",
        "core/image", "core/gallery", "core/video", "core/embed",
        "core/separator", "core/buttons", "core/button", "core/columns", "core/column", "core/group",
        "core/table", "core/html", "core/freeform", PatternContent.RefBlock,
    ];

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
            .Title("段落").Category(BlockCategories.Text).Icon("paragraph")
            .Attribute(BlockAttributeDefinition.RichText("text", "文字"))
            .Attribute(BlockAttributeDefinition.Enum("align", TextAligns, "对齐", "left"))
            .Attribute(BlockAttributeDefinition.Boolean("dropCap", "首字下沉"))
            .Content(BlockContent.Inline("text"))
            .RenderWith<ParagraphBlock>());

        registry.Add("core/heading", b => b
            .Title("标题").Category(BlockCategories.Text).Icon("heading")
            .Attribute(BlockAttributeDefinition.RichText("text", "文字"))
            .Attribute(BlockAttributeDefinition.WholeNumber("level", "级别", 2, 1, 6))
            .Attribute(BlockAttributeDefinition.Enum("align", TextAligns, "对齐", "left"))
            .Content(BlockContent.Inline("text"))
            .Supports(new BlockSupports { Anchor = true })
            .RenderWith<HeadingBlock>());

        registry.Add("core/list", b => b
            .Title("列表").Category(BlockCategories.Text).Icon("list")
            .Attribute(BlockAttributeDefinition.Boolean("ordered", "有序"))
            .Attribute(BlockAttributeDefinition.WholeNumber("start", "起始", 1, 0))
            .Content(BlockContent.Blocks("core/list-item"))
            .RenderWith<ListBlock>());

        registry.Add("core/list-item", b => b
            .Title("列表项").Category(BlockCategories.Text).Icon("list")
            .Attribute(BlockAttributeDefinition.RichText("text", "文字"))
            .Content(BlockContent.TextBlocks("text", "core/list"))
            .Parent("core/list")
            .RenderWith<ListItemBlock>());

        registry.Add("core/quote", b => b
            .Title("引用").Category(BlockCategories.Text).Icon("quote")
            .Attribute(BlockAttributeDefinition.RichText("text", "文字"))
            .Attribute(BlockAttributeDefinition.RichText("citation", "出处"))
            .Content(BlockContent.TextBlocks("text", "core/paragraph", "core/list"))
            .Supports(new BlockSupports { Align = AllAligns })
            .RenderWith<QuoteBlock>());

        // 代码的 text 在编辑器镜像里是 string；服务端声明成 richtext 才满足「内容属性必须是 richtext」这条注册表规则，
        // 但它既不清洗也不原样输出——用 PlainText 声明（Plain = true），保存时不按白名单清洗、渲染时整段 HTML 编码（见 CodeBlock）。
        registry.Add("core/code", b => b
            .Title("代码").Category(BlockCategories.Text).Icon("code")
            .Attribute(BlockAttributeDefinition.PlainText("text", "代码"))
            .Attribute(BlockAttributeDefinition.Text("language", "语言"))
            .Content(BlockContent.Inline("text"))
            .RenderWith<CodeBlock>());

        registry.Add("core/image", b => b
            .Title("图片").Category(BlockCategories.Media).Icon("media")
            .Attribute(BlockAttributeDefinition.Media("media", "媒体"))
            .Attribute(BlockAttributeDefinition.Url("src", "地址"))
            .Attribute(BlockAttributeDefinition.Text("alt", "替代文本"))
            .Attribute(BlockAttributeDefinition.RichText("caption", "说明"))
            .Attribute(BlockAttributeDefinition.WholeNumber("width", "宽"))
            .Attribute(BlockAttributeDefinition.WholeNumber("height", "高"))
            .Attribute(BlockAttributeDefinition.Enum("align", ImageAligns, "对齐", "none"))
            .Attribute(BlockAttributeDefinition.Url("link", "链接"))
            .Attribute(BlockAttributeDefinition.Enum("size", ImageSizeNames, "尺寸", "full"))
            .Content(BlockContent.None)
            .Supports(new BlockSupports { Align = AllAligns, Anchor = true })
            .RenderWith<ImageBlock>());

        registry.Add("core/gallery", b => b
            .Title("图集").Category(BlockCategories.Media).Icon("gallery")
            .Attribute(BlockAttributeDefinition.List("items", BlockAttributeType.Media, "媒体"))
            .Attribute(BlockAttributeDefinition.WholeNumber("columns", "列数", 3, 1, 8))
            .Attribute(BlockAttributeDefinition.RichText("caption", "说明"))
            .Content(BlockContent.None)
            .RenderWith<GalleryBlock>());

        registry.Add("core/video", b => b
            .Title("视频").Category(BlockCategories.Media).Icon("video")
            .Attribute(BlockAttributeDefinition.Media("media", "媒体"))
            .Attribute(BlockAttributeDefinition.Url("src", "地址"))
            .Attribute(BlockAttributeDefinition.Url("poster", "封面"))
            .Attribute(BlockAttributeDefinition.Boolean("autoplay", "自动播放"))
            .Attribute(BlockAttributeDefinition.Boolean("loop", "循环"))
            .Attribute(BlockAttributeDefinition.Boolean("muted", "静音"))
            .Attribute(BlockAttributeDefinition.Boolean("controls", "显示控件", defaultValue: true))
            .Content(BlockContent.None)
            .RenderWith<VideoBlock>());

        // 存储里只留地址与提供者名：嵌入的 HTML 每次按 IEmbedResolver 的白名单重新生成，
        // 所以没有「嵌入代码」属性——存下来的 HTML 既不可信，也会随提供者改版过期
        registry.Add("core/embed", b => b
            .Title("嵌入").Category(BlockCategories.Embed).Icon("embed")
            .Attribute(BlockAttributeDefinition.Url("url", "地址"))
            .Attribute(BlockAttributeDefinition.Text("provider", "来源"))
            .Content(BlockContent.None)
            .RenderWith<EmbedBlock>());

        registry.Add("core/separator", b => b
            .Title("分隔线").Category(BlockCategories.Design).Icon("divider")
            .Content(BlockContent.None)
            .RenderWith<SeparatorBlock>());

        registry.Add("core/buttons", b => b
            .Title("按钮组").Category(BlockCategories.Design).Icon("button")
            .Content(BlockContent.Blocks("core/button"))
            .RenderWith<ButtonsBlock>());

        registry.Add("core/button", b => b
            .Title("按钮").Category(BlockCategories.Design).Icon("button")
            .Attribute(BlockAttributeDefinition.RichText("text", "文字"))
            .Attribute(BlockAttributeDefinition.Url("url", "地址"))
            .Attribute(BlockAttributeDefinition.Enum("target", ["_self", "_blank"], "打开方式", "_self"))
            .Attribute(BlockAttributeDefinition.Text("style", "样式"))
            .Content(BlockContent.Inline("text"))
            .Parent("core/buttons")
            .RenderWith<ButtonBlock>());

        registry.Add("core/columns", b => b
            .Title("多列").Category(BlockCategories.Design).Icon("columns")
            .Attribute(BlockAttributeDefinition.Enum("verticalAlign", ["top", "center", "bottom"], "垂直对齐", "top"))
            .Content(BlockContent.Blocks("core/column"))
            .Supports(new BlockSupports { Align = WideAligns })
            .RenderWith<ColumnsBlock>());

        registry.Add("core/column", b => b
            .Title("栏").Category(BlockCategories.Design).Icon("columns")
            .Attribute(BlockAttributeDefinition.Text("width", "宽度"))
            .Content(BlockContent.Blocks())
            .Parent("core/columns")
            .RenderWith<ColumnBlock>());

        registry.Add("core/group", b => b
            .Title("分组").Category(BlockCategories.Design).Icon("package")
            .Attribute(BlockAttributeDefinition.Enum("tagName", ["div", "section", "aside", "header", "footer"], "标签", "div"))
            .Content(BlockContent.Blocks())
            .Supports(new BlockSupports
            {
                Align = WideAligns,
                BackgroundColor = true,
                TextColor = true,
                Padding = true,
                Anchor = true,
            })
            .RenderWith<GroupBlock>());

        // rows 是「对象元素的数组」，每个元素的形状固定为 { "cells": [richtext, …] }：属性类型系统的 items 只能写一层，
        // 表达不了「数组的数组」，所以用这个约定代替嵌套类型——BlockSanitizer 按「数组 + 对象元素」认出表格型属性，
        // 清洗每格的行内富文本（见 TableBlock 的注释）
        registry.Add("core/table", b => b
            .Title("表格").Category(BlockCategories.Text).Icon("table")
            .Attribute(BlockAttributeDefinition.List("rows", BlockAttributeType.Record, "行"))
            .Attribute(BlockAttributeDefinition.Boolean("hasHeader", "有表头"))
            .Attribute(BlockAttributeDefinition.RichText("caption", "说明"))
            .Content(BlockContent.None)
            .RenderWith<TableBlock>());

        registry.Add("core/html", b => b
            .Title("HTML").Category(BlockCategories.Text).Icon("code")
            .Attribute(BlockAttributeDefinition.Text("html", "HTML"))
            .Content(BlockContent.None)
            .RenderWith<HtmlBlock>());

        // 经典：经典编辑器（默认的编辑方式，照 WordPress）存下的整段 HTML；渲染时自动分段
        registry.Add("core/freeform", b => b
            .Title("经典").Category(BlockCategories.Text).Icon("posts")
            .Attribute(BlockAttributeDefinition.Text("html", "HTML"))
            .Content(BlockContent.None)
            .RenderWith<FreeformBlock>());

        // 同步样板的引用（WordPress 的 core/block）：只由插入器的「样板」页签与「创建样板」插入，所以不进区块列表；
        // 属性只有样板的内容 ID，渲染时现读样板，改一处处处变
        registry.Add(PatternContent.RefBlock, b => b
            .Title("同步样板").Category(BlockCategories.Design).Icon("layout")
            .Description("引用一个同步样板：样板改了，用到它的地方一起变。")
            .Keywords("样板", "同步", "pattern")
            .Attribute(BlockAttributeDefinition.WholeNumber("ref", "样板", min: 1))
            .Content(BlockContent.None)
            .Supports(new BlockSupports { ClassName = false, Inserter = false })
            .RenderWith<PatternRefBlock>());
    }

    private static BlockRegistry CreateDefault()
    {
        var registry = new BlockRegistry();
        Register(registry);
        registry.Freeze();
        return registry;
    }
}
