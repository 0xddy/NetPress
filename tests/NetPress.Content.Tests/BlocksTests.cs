using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Api.Models;
using NetPress.Blocks;
using NetPress.Kernel.Shells;
using NuGet.Versioning;

namespace NetPress.Contents.Tests;

/// <summary>区块注册表：登记规则（名字、标题、版本、属性与内容模型）、重复登记、移除、插件归属与冻结。</summary>
public sealed class BlockRegistryTests
{
    private static readonly PluginContext Acme = new("acme.cards", SemanticVersion.Parse("1.0.0"), "", false);

    [Fact]
    public void 登记规则重复登记移除插件归属与冻结()
    {
        // —— 步骤：登记规则：名字、标题、版本、属性与内容模型 ——
        var registry = new BlockRegistry();

        // 名字要写成「命名空间/名字」
        Assert.Contains("不合法", Assert.Throws<ArgumentException>(() => registry.Add(new BlockDefinition { Name = "Bad", Title = "坏" })).Message, StringComparison.Ordinal);
        Assert.Contains("不合法", Assert.Throws<ArgumentException>(() => registry.Add(new BlockDefinition { Name = "acme", Title = "坏" })).Message, StringComparison.Ordinal);

        // 没有标题、版本小于 1
        Assert.Contains("没有标题", Assert.Throws<ArgumentException>(() => registry.Add(new BlockDefinition { Name = "acme/a", Title = " " })).Message, StringComparison.Ordinal);
        Assert.Contains("要 ≥ 1", Assert.Throws<ArgumentException>(() => registry.Add(new BlockDefinition { Name = "acme/a", Title = "甲", Version = 0 })).Message, StringComparison.Ordinal);

        // 属性名、重复属性、枚举没有取值
        Assert.Contains("属性名", Assert.Throws<ArgumentException>(() => registry.Add("acme/a", b => b.Title("甲").Attribute(new BlockAttributeDefinition { Name = "Bad", Type = BlockAttributeType.Text }))).Message, StringComparison.Ordinal);
        Assert.Contains("声明了两次", Assert.Throws<ArgumentException>(() => registry.Add("acme/a", b => b
            .Title("甲")
            .Attribute(BlockAttributeDefinition.Text("x"))
            .Attribute(BlockAttributeDefinition.Text("x")))).Message, StringComparison.Ordinal);
        Assert.Contains("没有取值", Assert.Throws<ArgumentException>(() => registry.Add("acme/a", b => b
            .Title("甲")
            .Attribute(new BlockAttributeDefinition { Name = "align", Type = BlockAttributeType.Enum }))).Message, StringComparison.Ordinal);

        // 内容属性必须是已声明的 richtext
        Assert.Contains("必须是一个已声明的 richtext", Assert.Throws<ArgumentException>(() => registry.Add("acme/a", b => b
            .Title("甲")
            .Attribute(BlockAttributeDefinition.Text("text"))
            .Content(BlockContent.Inline("text")))).Message, StringComparison.Ordinal);
        Assert.Contains("必须是一个已声明的 richtext", Assert.Throws<ArgumentException>(() => registry.Add("acme/a", b => b
            .Title("甲")
            .Content(BlockContent.TextBlocks("text")))).Message, StringComparison.Ordinal);

        Assert.Empty(registry.All);

        // 命名空间可以是插件 ID（含点）；名字部分不能含点
        registry.Add("netpress.samples.events/event-card", b => b.Title("活动卡片"));
        Assert.NotNull(registry.Find("netpress.samples.events/event-card"));
        Assert.Contains("不合法", Assert.Throws<ArgumentException>(() => registry.Add(new BlockDefinition { Name = "acme/event.card", Title = "坏" })).Message, StringComparison.Ordinal);

        // —— 步骤：重复登记失败，移除有效，条目记到插件名下，冻结后只读 ——
        var core = new BlockRegistry();
        CoreBlocks.Register(core);
        var count = core.All.Count;

        // 同名登记两次
        Assert.Contains("已由 netpress 登记", Assert.Throws<InvalidOperationException>(() => core.Add("core/paragraph", b => b.Title("段落"))).Message, StringComparison.Ordinal);

        // 核心区块也能移除
        Assert.True(core.Remove("core/table"));
        Assert.False(core.Remove("core/table"));
        Assert.Null(core.Find("core/table"));
        Assert.Equal(count - 1, core.All.Count);

        // 插件视图把条目记到插件名下
        var plugin = (IBlockRegistry)core.ForPlugin(Acme);
        plugin.Add("acme/card", b => b.Title("卡片"));
        Assert.Equal("acme.cards", core.Find("acme/card")!.PluginId);
        Assert.Equal("netpress", core.Find("core/paragraph")!.PluginId);

        core.Freeze();
        Assert.Contains("已冻结", Assert.Throws<InvalidOperationException>(() => core.Add("acme/other", b => b.Title("别的"))).Message, StringComparison.Ordinal);
        Assert.Contains("已冻结", Assert.Throws<InvalidOperationException>(() => core.Remove("core/paragraph")).Message, StringComparison.Ordinal);
    }
}

/// <summary>核心区块的定义：名字、标题、分类与渲染方式，属性、内容模型与父区块都要和编辑器侧的镜像一致。</summary>
public sealed class CoreBlockDefinitionTests
{
    /// <summary>
    /// 编辑器侧镜像 client/editor/src/schema/definitions.ts 里的 12 个区块：属性名、JSON 类型名、缺省值（JSON 文本，null 表示没有缺省）。
    /// 服务端多出来的属性（dropCap、link、…）在下面单独核对。
    /// </summary>
    private static readonly (string Block, string Attribute, string Type, string? Default)[] Mirror =
    [
        ("core/paragraph", "text", "richtext", "\"\""),
        ("core/paragraph", "align", "enum", null),
        ("core/paragraph", "blockWidth", "enum", null),
        ("core/heading", "text", "richtext", "\"\""),
        ("core/heading", "level", "integer", "2"),
        ("core/heading", "align", "enum", null),
        ("core/heading", "blockWidth", "enum", null),
        ("core/list", "ordered", "boolean", "false"),
        ("core/list", "start", "integer", null),
        ("core/list", "reversed", "boolean", "false"),
        ("core/list", "type", "enum", null),
        ("core/list-item", "text", "richtext", "\"\""),
        ("core/quote", "text", "richtext", "\"\""),
        ("core/quote", "citation", "richtext", "\"\""),

        // 代码正文是标记为纯文本的 richtext，渲染时整段编码。
        ("core/code", "text", "richtext", "\"\""),
        ("core/code", "language", "string", "\"\""),
        ("core/code", "blockWidth", "enum", null),
        ("core/markdown", "source", "richtext", "\"\""),
        ("core/image", "media", "media", null),
        ("core/media-text", "mediaId", "media", null),
        ("core/media-text", "mediaUrl", "url", "\"\""),
        ("core/media-text", "mediaAlt", "string", "\"\""),
        ("core/media-text", "mediaType", "enum", null),
        ("core/media-text", "mediaPosition", "enum", "\"left\""),
        ("core/media-text", "mediaWidth", "number", "50"),
        ("core/media-text", "isStackedOnMobile", "boolean", "true"),
        ("core/media-text", "useFeaturedImage", "boolean", "false"),
        ("core/media-text", "imageFill", "boolean", "false"),
        ("core/more", "customText", "string", "\"\""),
        ("core/more", "noTeaser", "boolean", "false"),
        ("core/pullquote", "value", "richtext", "\"\""),
        ("core/pullquote", "citation", "richtext", "\"\""),
        ("core/preformatted", "content", "richtext", "\"\""),
        ("core/verse", "content", "richtext", "\"\""),
        ("core/read-more", "content", "richtext", "\"\""),
        ("core/read-more", "linkTarget", "string", "\"_self\""),
        ("core/categories", "taxonomy", "string", "\"category\""),
        ("core/categories", "displayAsDropdown", "boolean", "false"),
        ("core/categories", "showHierarchy", "boolean", "false"),
        ("core/categories", "showPostCounts", "boolean", "false"),
        ("core/categories", "showOnlyTopLevel", "boolean", "false"),
        ("core/categories", "showEmpty", "boolean", "false"),
        ("core/categories", "showLabel", "boolean", "true"),
        ("core/categories", "label", "richtext", "\"\""),
        ("core/latest-posts", "categories", "array", null),
        ("core/latest-posts", "selectedAuthor", "number", null),
        ("core/latest-posts", "postsToShow", "integer", "5"),
        ("core/latest-posts", "displayPostContent", "boolean", "false"),
        ("core/latest-posts", "displayPostContentRadio", "enum", "\"excerpt\""),
        ("core/latest-posts", "excerptLength", "integer", "55"),
        ("core/latest-posts", "displayAuthor", "boolean", "false"),
        ("core/latest-posts", "displayPostDate", "boolean", "false"),
        ("core/latest-posts", "displayFeaturedImage", "boolean", "false"),
        ("core/latest-posts", "featuredImageAlign", "enum", null),
        ("core/latest-posts", "featuredImageSizeSlug", "string", "\"thumbnail\""),
        ("core/latest-posts", "featuredImageSizeWidth", "number", null),
        ("core/latest-posts", "featuredImageSizeHeight", "number", null),
        ("core/latest-posts", "addLinkToFeaturedImage", "boolean", "false"),
        ("core/terms-query", "termQuery", "object", "{\"perPage\":10,\"taxonomy\":\"category\",\"order\":\"asc\",\"orderBy\":\"name\",\"include\":[],\"hideEmpty\":true,\"showNested\":false,\"inherit\":false}"),
        ("core/terms-query", "tagName", "enum", "\"div\""),
        ("core/term-name", "level", "integer", "0"),
        ("core/term-name", "levelOptions", "array", null),
        ("core/term-name", "isLink", "boolean", "false"),
        ("core/term-count", "bracketType", "enum", "\"round\""),
        ("core/tag-cloud", "numberOfTags", "integer", "45"),
        ("core/tag-cloud", "taxonomy", "string", "\"tag\""),
        ("core/tag-cloud", "showTagCounts", "boolean", "false"),
        ("core/tag-cloud", "smallestFontSize", "string", "\"8pt\""),
        ("core/tag-cloud", "largestFontSize", "string", "\"22pt\""),
        ("core/image", "src", "url", "\"\""),
        ("core/image", "title", "string", null),
        ("core/image", "alt", "string", null),
        ("core/image", "caption", "richtext", "\"\""),
        ("core/image", "width", "string", null),
        ("core/image", "height", "string", null),
        ("core/image", "aspectRatio", "string", null),
        ("core/image", "scale", "enum", null),
        ("core/image", "focalPoint", "object", null),
        ("core/image", "align", "enum", "\"none\""),
        ("core/cover", "media", "media", null),
        ("core/cover", "src", "url", "\"\""),
        ("core/cover", "alt", "string", null),
        ("core/cover", "backgroundType", "enum", "\"image\""),
        ("core/cover", "useFeaturedImage", "boolean", "false"),
        ("core/cover", "dimRatio", "integer", "100"),
        ("core/cover", "isDark", "boolean", "true"),
        ("core/cover", "contentPosition", "enum", "\"center center\""),
        ("core/cover", "focalPoint", "object", null),
        ("core/cover", "hasParallax", "boolean", "false"),
        ("core/cover", "isRepeated", "boolean", "false"),
        ("core/cover", "tagName", "enum", "\"div\""),
        ("core/html", "html", "string", "\"\""),
        ("core/columns", "verticalAlign", "enum", "\"top\""),
        ("core/column", "width", "string", "\"\""),
        ("core/group", "tagName", "enum", "\"div\""),
        ("core/button", "target", "string", null),
        ("core/button", "rel", "string", null),
        ("core/search", "label", "richtext", null),
        ("core/search", "showLabel", "boolean", "true"),
        ("core/search", "placeholder", "string", "\"\""),
        ("core/search", "width", "number", null),
        ("core/search", "widthUnit", "string", null),
        ("core/search", "buttonText", "richtext", null),
        ("core/search", "buttonPosition", "string", "\"button-outside\""),
        ("core/search", "buttonUseIcon", "boolean", "false"),
        ("core/search", "query", "object", "{}"),
        ("core/search", "tagName", "string", "\"\""),
    ];

    private static readonly Dictionary<string, BlockAttributeType> JsonTypes = new(StringComparer.Ordinal)
    {
        ["string"] = BlockAttributeType.Text,
        ["integer"] = BlockAttributeType.WholeNumber,
        ["number"] = BlockAttributeType.Number,
        ["boolean"] = BlockAttributeType.Boolean,
        ["enum"] = BlockAttributeType.Enum,
        ["array"] = BlockAttributeType.List,
        ["object"] = BlockAttributeType.Record,
        ["richtext"] = BlockAttributeType.RichText,
        ["media"] = BlockAttributeType.Media,
        ["ref"] = BlockAttributeType.Ref,
        ["color"] = BlockAttributeType.Color,
        ["url"] = BlockAttributeType.Url,
    };

    [Fact]
    public void 核心区块的定义与编辑器镜像一致()
    {
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);

        // —— 步骤：名字、标题、分类与渲染方式 ——
        Assert.Equal(["core/terms-query"], registry.Find("core/term-template")!.Ancestor);
        Assert.Empty(registry.Find("core/term-template")!.Parent);
        Assert.Equal([BlockContextKeys.TermQuery], registry.Find("core/terms-query")!.ProvidesContext);
        Assert.Equal([BlockContextKeys.TermId, BlockContextKeys.Taxonomy], registry.Find("core/term-name")!.UsesContext);
        Assert.Equal(CoreBlocks.Names.Order(StringComparer.Ordinal), registry.All.Select(static d => d.Name).Order(StringComparer.Ordinal));
        Assert.Equal(registry.All.Count, registry.All.Select(static d => d.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(registry.All, static d => Assert.False(string.IsNullOrWhiteSpace(d.Title)));
        Assert.Equal(BlockCategories.Widgets, registry.Find("core/page-list")!.Category);
        var search = registry.Find("core/search")!;
        Assert.Equal(BlockCategories.Widgets, search.Category);
        Assert.Equal(["left", "center", "right"], search.Supports.Align);
        Assert.False(search.Supports.Padding);
        Assert.Equal(["top", "bottom", "left", "right"], search.Supports.Margin);
        Assert.Null(search.Attribute("textAlign"));
        Assert.Null(search.Attribute("blockWidth"));
        Assert.All(registry.All, static d => Assert.Contains(d.Category, new[] { "text", "media", "design", "widgets", "embed", "theme" }, StringComparer.Ordinal));
        Assert.All(registry.All, static d => Assert.Equal("netpress", d.PluginId));

        // 所有核心区块都有 C# 渲染器。
        Assert.Equal(
            CoreBlocks.Names.Order(StringComparer.Ordinal),
            registry.All.Where(static d => d.Render.Kind == BlockRenderKind.Renderer).Select(static d => d.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(registry.All, static d => d.Render.Kind != BlockRenderKind.Renderer);

        // —— 步骤：属性与编辑器镜像一致 ——
        foreach (var (block, name, type, json) in Mirror)
        {
            var definition = registry.Find(block);
            Assert.NotNull(definition);
            var attribute = definition.Attribute(name);
            Assert.NotNull(attribute);
            Assert.Equal(JsonTypes[type], attribute.Type);
            Assert.Equal(json, attribute.Default?.GetRawText());
        }

        // 服务端在镜像之外多声明的属性
        Assert.Equal(["text", "customCss", "blockWidth", "border", "borderTop", "borderRight", "borderBottom", "borderLeft", "borderRadius", "gradient", "customGradient", "align", "dropCap", "elements"], registry.Find("core/paragraph")!.Attributes.Select(static a => a.Name));
        Assert.Equal(["media", "src", "title", "alt", "duotone", "duotonePreset", "isDecorative", "lightbox", "caption", "width", "height", "align", "link", "size", "linkDestination", "aspectRatio", "scale", "focalPoint", "linkTarget", "rel", "linkClass"], registry.Find("core/image")!.Attributes.Select(static a => a.Name));

        // 约束
        var level = registry.Find("core/heading")!.Attribute("level")!;
        Assert.Equal(1, level.Min);
        Assert.Equal(6, level.Max);
        Assert.Null(registry.Find("core/list")!.Attribute("start")!.Min);
        var columns = registry.Find("core/gallery")!.Attribute("columns")!;
        Assert.Equal((1, 8), (columns.Min, columns.Max));
        Assert.Null(columns.Default);
        Assert.Null(registry.Find("core/image")!.Attribute("aspectRatio")!.Default);
        Assert.Equal(BlockAttributeType.Media, registry.Find("core/gallery")!.Attribute("items")!.Items);
        Assert.Equal(BlockAttributeType.Record, registry.Find("core/table")!.Attribute("rows")!.Items);

        // —— 步骤：内容模型与父区块与编辑器镜像一致 ——
        Assert.Equal(BlockContentKind.Inline, registry.Find("core/paragraph")!.Content.Kind);
        Assert.Equal("text", registry.Find("core/paragraph")!.Content.Attribute);
        Assert.Equal(["core/list-item"], registry.Find("core/list")!.Content.Allowed);
        Assert.Equal(BlockContentKind.TextBlocks, registry.Find("core/list-item")!.Content.Kind);
        Assert.Equal(["core/list"], registry.Find("core/list-item")!.Content.Allowed);
        Assert.Equal(["core/list"], registry.Find("core/list-item")!.Parent);
        var quote = registry.Find("core/quote")!;
        Assert.Empty(quote.Content.Allowed);
        Assert.Null(quote.Attribute("allowedBlocks")!.Default);
        Assert.Equal(BlockContentKind.None, registry.Find("core/image")!.Content.Kind);
        var cover = registry.Find("core/cover")!;
        Assert.Equal(typeof(CoverBlock), cover.Render.RendererType);
        Assert.Equal(BlockContentKind.Blocks, cover.Content.Kind);
        Assert.Empty(cover.Content.Allowed);
        Assert.Equal((0, 100), (cover.Attribute("dimRatio")!.Min, cover.Attribute("dimRatio")!.Max));
        Assert.Equal(["left", "center", "right", "wide", "full"], cover.Supports.Align);
        Assert.True(cover.Supports.MinHeight && cover.Supports.Padding && cover.Supports.Anchor && cover.Supports.TemplateLock);
        Assert.Equal(["top", "bottom"], cover.Supports.Margin);
        Assert.Equal(["core/column"], registry.Find("core/columns")!.Content.Allowed);
        Assert.Equal(["core/columns"], registry.Find("core/column")!.Parent);
        Assert.Empty(registry.Find("core/column")!.Content.Allowed);
        Assert.Equal(["core/buttons"], registry.Find("core/button")!.Parent);

        // supports
        Assert.True(registry.Find("core/heading")!.Supports.Anchor);
        Assert.Equal(["left", "center", "right", "wide", "full"], registry.Find("core/image")!.Supports.Align);
        Assert.Equal(["top", "bottom", "left", "right"], registry.Find("core/image")!.Supports.Margin);
        Assert.Equal(["wide", "full"], registry.Find("core/columns")!.Supports.Align);
        var group = registry.Find("core/group")!.Supports;
        Assert.Equal((true, true, true, true), (group.BackgroundColor, group.TextColor, group.Padding, group.Anchor));
        // 引用、简码和正文边界不支持作者 class；脚注与废弃作者块保留专用插入流程。
        Assert.All(registry.All, static d =>
        {
            Assert.Equal(d.Name != PatternContent.RefBlock && d.Name is not ("core/more" or "core/nextpage" or "core/shortcode"), d.Supports.ClassName);
            Assert.Equal(d.Name != PatternContent.RefBlock && d.Name is not ("core/footnotes" or "core/post-author" or "core/template-part"), d.Supports.Inserter);
        });
        Assert.All(new[] { "core/more", "core/nextpage" }, name => Assert.Equal((false, true, false), (registry.Find(name)!.Supports.ClassName, registry.Find(name)!.Supports.Inserter, registry.Find(name)!.Supports.Visibility)));
        Assert.False(registry.Find("core/more")!.Supports.Multiple);
        Assert.Equal((false, false), (registry.Find(PatternContent.RefBlock)!.Supports.ClassName, registry.Find(PatternContent.RefBlock)!.Supports.Inserter));
        var footnotes = registry.Find("core/footnotes")!.Supports;
        Assert.True(footnotes.ClassName);
        Assert.False(footnotes.Inserter);
        Assert.False(footnotes.Multiple);

        // 锁定控件默认开启，结构容器提供内部模板锁定。
        Assert.True(new BlockSupports().Lock);
        Assert.False(new BlockSupports().TemplateLock);
        Assert.True(BlockSupports.None.Lock);
        Assert.False(BlockSupports.None.TemplateLock);
        // 原生结构叶子不允许单独锁定；仍逐一定义核对，避免整体放宽锁定契约。
        Assert.All(registry.All, static d => Assert.Equal(d.Name is not ("core/accordion-heading" or "core/accordion-panel" or "core/tab-list" or "core/tab-panels"), d.Supports.Lock));
        Assert.Equal(
            ["core/accordion-panel", "core/column", "core/columns", "core/cover", "core/group", "core/media-text"],
            registry.All.Where(static d => d.Supports.TemplateLock).Select(static d => d.Name).Order(StringComparer.Ordinal));

        // API 源生成序列化始终输出两个布尔字段，包括缺省值与显式关闭。
        var defaults = JsonSerializer.SerializeToElement(new BlockDefinitionResponse(), ApiJsonContext.Default.BlockDefinitionResponse).GetProperty("supports");
        Assert.True(defaults.GetProperty("lock").GetBoolean());
        Assert.False(defaults.GetProperty("templateLock").GetBoolean());
        var explicitSupports = JsonSerializer.SerializeToElement(
            new BlockDefinitionResponse { Supports = new BlockSupportsResponse { Lock = false, TemplateLock = true } },
            ApiJsonContext.Default.BlockDefinitionResponse).GetProperty("supports");
        Assert.False(explicitSupports.GetProperty("lock").GetBoolean());
        Assert.True(explicitSupports.GetProperty("templateLock").GetBoolean());
    }
}

/// <summary>区块 schema：补缺省值与按版本迁移；校验通过的不报错，每条规则各有一个反例。</summary>
public sealed class BlockSchemaTests
{
    private static readonly BlockDefinition Everything = new()
    {
        Name = "acme/all",
        Title = "全部",
        Attributes =
        [
            BlockAttributeDefinition.Text("plain", "文字", maxLength: 3),
            BlockAttributeDefinition.Text("slug", "标识", pattern: "^[a-z]+$"),
            BlockAttributeDefinition.WholeNumber("level", "级别", 2, 1, 6),
            BlockAttributeDefinition.Number("ratio", "比例", 0.5, 0, 1),
            BlockAttributeDefinition.Boolean("flag", "开关"),
            BlockAttributeDefinition.Enum("align", ["left", "right"], "对齐"),
            BlockAttributeDefinition.List("ids", BlockAttributeType.Media, "媒体"),
            BlockAttributeDefinition.Record("meta", "元数据"),
            BlockAttributeDefinition.RichText("text", "正文"),
            BlockAttributeDefinition.Media("poster", "封面"),
            BlockAttributeDefinition.Ref("event", "content:event", "活动"),
            BlockAttributeDefinition.Color("bg", "背景"),
            BlockAttributeDefinition.Url("link", "链接"),
            new BlockAttributeDefinition { Name = "must", Type = BlockAttributeType.Text, Title = "必填项", Required = true },
        ],
    };

    [Fact]
    public void 补缺省值只补缺的并按版本迁移()
    {
        // —— 步骤：补缺省值只补缺的，不动已有的也不动没声明的 ——
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        var paragraph = registry.Find("core/paragraph")!;

        var filled = BlockSchema.ApplyDefaults(paragraph, Parse("""{ "text": "甲", "extra": 1, "lock": { "move": true, "remove": false }, "templateLock": false }"""));
        Assert.Equal("甲", filled.GetProperty("text").GetString());
        Assert.False(filled.TryGetProperty("align", out _));
        Assert.False(filled.TryGetProperty("blockWidth", out _));
        Assert.False(filled.GetProperty("dropCap").GetBoolean());
        Assert.Equal(1, filled.GetProperty("extra").GetInt32());
        Assert.True(filled.GetProperty("lock").GetProperty("move").GetBoolean());
        Assert.False(filled.GetProperty("lock").GetProperty("remove").GetBoolean());
        Assert.False(filled.GetProperty("templateLock").GetBoolean());
        Assert.Empty(BlockSchema.Validate(paragraph, filled));

        // 没有属性、不是对象时也补
        Assert.Equal("", BlockSchema.ApplyDefaults(paragraph, null).GetProperty("text").GetString());
        Assert.Equal("", BlockSchema.ApplyDefaults(paragraph, Parse("3")).GetProperty("text").GetString());

        // 没有缺省值的属性不会凭空出现
        var image = BlockSchema.ApplyDefaults(registry.Find("core/image")!, null);
        Assert.False(image.TryGetProperty("width", out _));
        Assert.False(image.TryGetProperty("media", out _));

        // 不用补时原样返回
        var complete = BlockSchema.ApplyDefaults(paragraph, Parse("""{ "text": "甲", "align": "center", "dropCap": true }"""));
        Assert.True(complete.GetProperty("dropCap").GetBoolean());
        Assert.Empty(BlockSchema.ApplyDefaults(paragraph with { Attributes = [] }, null).EnumerateObject());
        var separator = BlockSchema.ApplyDefaults(registry.Find("core/separator")!, null);
        Assert.Equal("hr", separator.GetProperty("tagName").GetString());
        Assert.Equal("alpha-channel", separator.GetProperty("opacity").GetString());

        // —— 步骤：迁移按版本调用迁移函数，没有函数就只盖版本号 ——
        var withMigrate = new BlockDefinition
        {
            Name = "acme/x",
            Title = "甲",
            Version = 2,
            Migrate = static (attrs, from) =>
            {
                attrs["moved"] = attrs["old"]?.DeepClone();
                attrs["from"] = from;
                attrs.Remove("old");
                return attrs;
            },
        };
        var block = new Block { Id = "b1", Type = "acme/x", Attrs = Parse("""{ "old": 7 }"""), Children = [new Block { Type = "acme/y" }] };

        var migrated = BlockSchema.Migrate(withMigrate, block);
        Assert.Equal(2, migrated.Version);
        Assert.Equal("b1", migrated.Id);
        Assert.Equal(7, migrated.Attrs!.Value.GetProperty("moved").GetInt32());
        Assert.Equal(1, migrated.Attrs!.Value.GetProperty("from").GetInt32());
        Assert.False(migrated.Attrs!.Value.TryGetProperty("old", out _));
        Assert.Single(migrated.Children);

        // 版本已经够新：同一个实例
        Assert.Same(migrated, BlockSchema.Migrate(withMigrate, migrated));
        Assert.Same(block, BlockSchema.Migrate(new BlockDefinition { Name = "acme/x", Title = "甲" }, block));

        // 没有迁移函数：只盖版本号，属性照旧
        var stamped = BlockSchema.Migrate(new BlockDefinition { Name = "acme/x", Title = "甲", Version = 3 }, block);
        Assert.Equal(3, stamped.Version);
        Assert.Equal(7, stamped.Attrs!.Value.GetProperty("old").GetInt32());
    }

    [Fact]
    public void 校验通过的不报错每条规则各有一个反例()
    {
        // —— 步骤：校验通过的属性不报错 ——
        var attrs = Parse("""
            {
              "plain": "甲乙丙", "slug": "abc", "level": 3, "ratio": 0.25, "flag": true, "align": "right",
              "ids": [1, 2], "meta": { "a": 1 }, "text": "<b>甲</b>", "poster": 42, "event": 7,
              "bg": "accent-1", "link": "/a/b", "must": "有"
            }
            """);

        Assert.Empty(BlockSchema.Validate(Everything, attrs));

        // 地址：绝对 http(s) 也行；没给的非必填属性不报错
        Assert.Empty(BlockSchema.Validate(Everything, Parse("""{ "link": "https://a.b/c", "must": "有" }""")));
        Assert.Empty(BlockSchema.Validate(Everything, Parse("""{ "link": "", "must": "有" }""")));
        Assert.Empty(BlockSchema.Validate(Everything, Parse("""{ "ids": [], "must": "有", "bogus": "没声明的键不管" }""")));

        // —— 步骤：每条规则各有一个反例 ——
        var bad = Parse("""
            {
              "plain": "甲乙丙丁", "slug": "ABC", "level": 9, "ratio": 2, "flag": "是", "align": "middle",
              "ids": [1, "x"], "meta": [1], "text": 5, "poster": 0, "event": -1,
              "bg": "Accent 1", "link": "javascript:alert(1)"
            }
            """);

        var errors = BlockSchema.Validate(Everything, bad).ToDictionary(static e => e.Attribute, static e => e.Message, StringComparer.Ordinal);

        Assert.Equal("文字最多 3 个字", errors["plain"]);
        Assert.Equal("标识的格式不对", errors["slug"]);
        Assert.Equal("级别要在 1 到 6 之间", errors["level"]);
        Assert.Equal("比例要在 0 到 1 之间", errors["ratio"]);
        Assert.Equal("开关要是「是」或「否」", errors["flag"]);
        Assert.Equal("对齐只能是 left / right", errors["align"]);
        Assert.Equal("媒体要是媒体 ID", errors["ids[1]"]);
        Assert.Equal("元数据要是一个对象", errors["meta"]);
        Assert.Equal("正文要是文字", errors["text"]);
        Assert.Equal("封面要是媒体 ID", errors["poster"]);
        Assert.Equal("活动要是内容 ID", errors["event"]);
        Assert.Equal("背景要是调色板里的颜色名", errors["bg"]);
        Assert.Equal("链接要是 http(s) 地址，或以 / 开头的站内地址", errors["link"]);
        Assert.Equal("必填项不能为空", errors["must"]);
        Assert.Equal(14, errors.Count);

        // 数组本身不是数组、单边上下限、协议相对地址
        Assert.Equal("媒体要是一组值", Assert.Single(BlockSchema.Validate(Everything, Parse("""{ "ids": 1, "must": "有" }"""))).Message);
        Assert.Equal("链接要是 http(s) 地址，或以 / 开头的站内地址", Assert.Single(BlockSchema.Validate(Everything, Parse("""{ "link": "//evil.example", "must": "有" }"""))).Message);
        var oneSided = new BlockDefinition
        {
            Name = "acme/one",
            Title = "单边",
            Attributes = [BlockAttributeDefinition.WholeNumber("start", "起始", 1, 0), BlockAttributeDefinition.WholeNumber("cap", "上限", max: 8)],
        };
        Assert.Equal(
            ["起始不能小于 0", "上限不能大于 8"],
            BlockSchema.Validate(oneSided, Parse("""{ "start": -1, "cap": 9 }""")).Select(static e => e.Message));
        Assert.Equal("起始要是整数", Assert.Single(BlockSchema.Validate(oneSided, Parse("""{ "start": 1.5 }"""))).Message);
    }

    internal static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

/// <summary><c>block.json</c> 清单：示例清单读成定义、内容模型与变体、坏清单报错带路径、扫插件目录登记（坏的跳过不影响建站）。</summary>
public sealed class BlockManifestTests
{
    /// <summary>18 里的 block.json 示例（命名空间用不带点的 acme：注册表的区块名规则不收点号）。</summary>
    private const string EventCard = """
        {
          "$schema": "https://netpress.dev/schemas/block.v1.json",
          "name": "acme/event-card",
          "title": "活动卡片",
          "category": "widgets",
          "icon": "calendar",
          "version": 2,
          "keywords": [ "活动", "日历" ],
          "attributes": {
            "event":   { "type": "ref", "to": "content:event", "title": "活动" },
            "showMap": { "type": "boolean", "default": false, "title": "显示地图" }
          },
          "supports": {
            "align": [ "wide", "full" ],
            "color": { "background": true, "text": true },
            "spacing": { "padding": true, "margin": [ "top", "bottom" ] },
            "anchor": true
          },
          "usesContext": [ "contentId" ],
          "cache": { "vary": [ "attrs" ], "tags": [ "content:{attrs.event}" ] },
          "render": "render.liquid",
          "editor": null,
          "style": "event-card.css",
          "viewModule": null
        }
        """;

    [Fact]
    public void 读示例清单内容模型变体与扫插件目录()
    {
        // —— 步骤：读示例清单成区块定义 ——
        var definition = BlockManifestReader.Read(EventCard, Path.Combine("plugins", "acme", "blocks", "event-card"));

        Assert.Equal("acme/event-card", definition.Name);
        Assert.Equal("活动卡片", definition.Title);
        Assert.Equal("widgets", definition.Category);
        Assert.Equal("calendar", definition.Icon);
        Assert.Equal(2, definition.Version);
        Assert.Equal(["活动", "日历"], definition.Keywords);

        // 属性按 JSON 顺序
        Assert.Equal(["event", "showMap"], definition.Attributes.Select(static a => a.Name));
        var @event = definition.Attribute("event")!;
        Assert.Equal((BlockAttributeType.Ref, "content:event", "活动"), (@event.Type, @event.To, @event.Title));
        Assert.Null(@event.Default);
        Assert.False(definition.Attribute("showMap")!.Default!.Value.GetBoolean());

        Assert.Equal(BlockContentKind.None, definition.Content.Kind);
        Assert.Equal(["wide", "full"], definition.Supports.Align);
        Assert.True(definition.Supports.BackgroundColor);
        Assert.True(definition.Supports.TextColor);
        Assert.True(definition.Supports.Padding);
        Assert.Equal(["top", "bottom"], definition.Supports.Margin);
        Assert.True(definition.Supports.Anchor);
        Assert.True(definition.Supports.ClassName);
        Assert.True(definition.Supports.Lock);
        Assert.False(definition.Supports.TemplateLock);
        Assert.Equal(["contentId"], definition.UsesContext);
        Assert.Equal(["attrs"], definition.Cache!.Vary);
        Assert.Equal(["content:{attrs.event}"], definition.Cache!.Tags);
        Assert.Equal(BlockRenderKind.Liquid, definition.Render.Kind);
        Assert.Equal(Path.Combine("plugins", "acme", "blocks", "event-card", "render.liquid"), definition.Render.Template);
        Assert.Equal("event-card.css", definition.Style);
        Assert.Null(definition.Editor);
        Assert.Null(definition.ViewModule);
        Assert.Empty(definition.Variations);

        // —— 步骤：内容模型与变体 ——
        var note = BlockManifestReader.Read("""
            {
              "name": "acme/note",
              "title": "便签",
              "attributes": { "text": { "type": "richtext", "title": "文字", "default": "" } },
              "content": { "kind": "textblocks", "attribute": "text", "allowed": [ "core/paragraph" ] },
              "parent": [ "core/group" ],
              "providesContext": [ "noteId" ],
              "variations": [ { "name": "warn", "title": "警示", "attributes": { "text": "注意" }, "icon": "alert" } ]
            }
            """, null);

        Assert.Equal(BlockContentKind.TextBlocks, note.Content.Kind);
        Assert.Equal("text", note.Content.Attribute);
        Assert.Equal(["core/paragraph"], note.Content.Allowed);
        Assert.Equal(["core/group"], note.Parent);
        Assert.Equal(["noteId"], note.ProvidesContext);
        var variation = Assert.Single(note.Variations);
        Assert.Equal(("warn", "警示", "alert"), (variation.Name, variation.Title, variation.Icon));
        Assert.Equal("注意", variation.Attributes.GetProperty("text").GetString());
        Assert.Equal(BlockRenderKind.None, note.Render.Kind);
        Assert.True(note.Supports.Lock);
        Assert.False(note.Supports.TemplateLock);

        // 没有 render 的清单进注册表也不报错
        var registry = new BlockRegistry();
        registry.Add(note);
        Assert.NotNull(registry.Find("acme/note"));

        // —— 步骤：扫插件目录登记清单，坏的跳过不影响建站 ——
        var root = Path.Combine(Path.GetTempPath(), "netpress-tests", $"blocks-{Guid.NewGuid():N}");
        try
        {
            Write(root, "card", """
                {
                  "name": "acme/card",
                  "title": "卡片",
                  "attributes": { "title": { "type": "string", "default": "" } },
                  "supports": { "lock": false, "templateLock": true },
                  "render": "render.liquid"
                }
                """);
            Write(root, "broken", """{ "name": "NOPE", "title": "坏的" }""");
            Write(root, "clash", """{ "name": "core/paragraph", "title": "抢名字" }""");

            var registries = new RegistrySet();
            var plugin = new PluginContext("acme.cards", SemanticVersion.Parse("1.2.3"), root, false);
            using var host = new ServiceCollection().BuildServiceProvider();
            new BlockRegistryContributor().AddRegistries(registries, new ShellBuildContext(null!, [plugin], host));

            var scanned = registries.Get<IBlockRegistry>();
            var card = scanned.Find("acme/card");
            Assert.NotNull(card);
            Assert.Equal("acme.cards", card.PluginId);
            Assert.Equal(Path.Combine(root, "blocks", "card", "render.liquid"), card.Render.Template);
            Assert.False(card.Supports.Lock);
            Assert.True(card.Supports.TemplateLock);

            // 核心区块照样在，抢名字的与名字不合法的都被跳过
            Assert.Equal(CoreBlocks.Names.Count + 1, scanned.All.Count);
            Assert.Equal("netpress", scanned.Find("core/paragraph")!.PluginId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{ "name": "Acme/Card", "title": "卡片" }""", "区块名")]
    [InlineData("""{ "name": "acme/card" }""", "没有 title")]
    [InlineData("""{ "name": "acme/card", "title": "卡片", "version": 0 }""", "version 要 ≥ 1")]
    [InlineData("""{ "name": "acme/card", "title": "卡片", "attributes": { "x": { "type": "bogus" } } }""", "不认识")]
    [InlineData("""{ "name": "acme/card", "title": "卡片", "attributes": { "X": { "type": "string" } } }""", "属性名")]
    [InlineData("""{ "name": "acme/card", "title": "卡片", "attributes": { "x": { "type": "array", "items": "bogus" } } }""", "不认识")]
    [InlineData("""{ "name": "acme/card", "title": "卡片", "attributes": { "x": { "type": "enum" } } }""", "没有 values")]
    [InlineData("""{ "name": "acme/card", "title": "卡片", "content": { "kind": "inline" } }""", "content.attribute")]
    [InlineData("""{ "name": "acme/card", "title": "卡片", "content": { "kind": "bogus" } }""", "content.kind")]
    [InlineData("""{ "name": "acme/card", "title": "卡片", "variations": [ { "name": "a" } ] }""", "变体缺少")]
    [InlineData("""{ "name": "acme/card", "title": "卡片", "supports": { "lock": "false" } }""", "不是合法的 JSON")]
    [InlineData("""{ "name": "acme/card", "title": "卡片", "supports": { "templateLock": "all" } }""", "不是合法的 JSON")]
    [InlineData("{ oops", "不是合法的 JSON")]
    public void 坏清单报错并带上路径(string json, string expected)
    {
        var error = Assert.Throws<BlockManifestException>(() => BlockManifestReader.Read(json, Path.Combine("plugins", "acme", "blocks", "card")));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.Equal(Path.Combine("plugins", "acme", "blocks", "card", "block.json"), error.Path);
        Assert.StartsWith(error.Path, error.Message, StringComparison.Ordinal);
    }

    private static void Write(string root, string name, string json)
    {
        var directory = Path.Combine(root, "blocks", name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "block.json"), json);
    }
}

/// <summary>核心渲染器的分发：按定义分发、渲染前补缺省值与迁移、经典区块的自动分段、异步入口与同步入口一致。</summary>
public sealed class BlockDispatcherTests
{
    [Fact]
    public async Task 按定义分发补缺省值迁移经典区块自动分段与异步入口()
    {
        // —— 步骤：按定义分发，未知空块不输出，未知父块保留可识别的子内容 ——
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Remove("core/separator");
        registry.Freeze();
        var renderer = new CoreBlockRenderer(registry);

        var tree = BlockTree.Parse("""
            {
              "v": 1,
              "blocks": [
                { "type": "core/paragraph", "attrs": { "text": "甲" } },
                { "type": "core/separator" },
                { "type": "core/gallery", "attrs": { "columns": 2 } },
                { "type": "acme/unknown" }
              ]
            }
            """);

        Assert.Equal("<p>甲</p>\n", renderer.Render(tree).Value);

        var unknown = BlockTree.Parse("""
            { "v": 1, "blocks": [
              { "id": "before", "type": "core/paragraph", "attrs": { "text": "前" } },
              { "id": "missing", "name": "保留的父名称", "type": "acme/missing", "attrs": { "text": "恢复后父正文", "html": "<script>parentAttack()</script>", "future": [null, 7, true] }, "children": [
                { "id": "child", "type": "core/paragraph", "attrs": { "text": "子段落" } },
                { "id": "nested", "name": "未知嵌套", "type": "acme/nested", "attrs": { "html": "<b>父属性不执行</b>" }, "children": [
                  { "id": "grandchild", "type": "core/paragraph", "attrs": { "text": "孙段落" } }
                ] }
              ] },
              { "id": "empty", "type": "acme/empty", "attrs": { "html": "<script>emptyAttack()</script>" } },
              { "id": "after", "type": "core/paragraph", "attrs": { "text": "后" } }
            ] }
            """);
        var savedUnknown = unknown.ToJson();
        const string fallback = "<p>前</p>\n<p>子段落</p>\n<p>孙段落</p>\n<p>后</p>\n";
        Assert.Equal(fallback, renderer.Render(unknown).Value);
        Assert.Equal(fallback, (await renderer.RenderAsync(unknown, cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal(savedUnknown, unknown.ToJson());
        Assert.Equal(savedUnknown, BlockTree.Parse(savedUnknown).ToJson());

        // 只清洗外壳，已知子块仍正常渲染（包括标题锚点）。注释吞掉第二个插槽时，两个子块仍按原序输出一次。
        var withShell = BlockTree.Parse("""
            { "v": 1, "blocks": [
              { "type": "acme/card", "attrs": {
                "html": "<b>原始属性正文</b>",
                "_netpressWpMarkup": [
                  "<div class=\"wp-card\" onclick=\"shellAttack()\"><p>外壳前</p><script>shellAttack()</script>",
                  "<p onmouseover=\"middleAttack()\">外壳中</p>",
                  "<p>外壳后</p></div>"
                ]
              }, "children": [
                { "type": "core/heading", "attrs": { "text": "子标题", "anchor": "known-heading" } },
                { "type": "core/paragraph", "attrs": { "text": "子正文" } }
              ] },
              { "type": "acme/broken-card", "attrs": { "_netpressWpMarkup": ["<div>退化外壳", "<!--", "--></div>"] }, "children": [
                { "type": "core/paragraph", "attrs": { "text": "退化子一" } },
                { "type": "core/paragraph", "attrs": { "text": "退化子二" } }
              ] }
            ] }
            """);
        var savedWithShell = withShell.ToJson();
        const string composed = "<div class=\"wp-card\"><p>外壳前</p><h2 id=\"known-heading\">子标题</h2>\n"
            + "<p>外壳中</p><p>子正文</p>\n<p>外壳后</p></div>"
            + "<div>退化外壳</div><p>退化子一</p>\n<p>退化子二</p>\n";
        Assert.Equal(composed, renderer.Render(withShell).Value);
        Assert.Equal(composed, (await renderer.RenderAsync(withShell, cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal(savedWithShell, withShell.ToJson());
        Assert.Equal(savedWithShell, BlockTree.Parse(savedWithShell).ToJson());

        // 同一渲染器在定义恢复后重新按正常定义分发，降级结果不能遮住恢复后的父块。
        var recoveringRegistry = new BlockRegistry();
        CoreBlocks.Register(recoveringRegistry);
        var recovering = new CoreBlockRenderer(recoveringRegistry);
        Assert.Equal(fallback, recovering.Render(unknown).Value);
        recoveringRegistry.Add("acme/missing", b => b.Title("已恢复")
            .Attribute(BlockAttributeDefinition.RichText("text", "正文"))
            .Content(BlockContent.Inline("text")).RenderWith<ParagraphBlock>());
        Assert.Equal("<p>前</p>\n<p>恢复后父正文</p>\n<p>后</p>\n", recovering.Render(unknown).Value);
        Assert.Equal(savedUnknown, unknown.ToJson());

        // SupportedTypes 跟着注册表走
        Assert.DoesNotContain("core/separator", renderer.SupportedTypes);
        Assert.Contains("core/paragraph", renderer.SupportedTypes);
        Assert.Equal(CoreBlocks.Names.Count - 1, renderer.SupportedTypes.Count);
        Assert.Equal(CoreBlocks.Names.Count, new CoreBlockRenderer().SupportedTypes.Count);

        // —— 步骤：渲染前补缺省值与迁移，属性读不出来的区块不输出 ——
        var versioned = new BlockRegistry();
        CoreBlocks.Register(versioned);
        versioned.Remove("core/heading");
        versioned.Add("core/heading", b => b
            .Title("标题")
            .Version(2)
            .Attribute(BlockAttributeDefinition.RichText("text", "文字"))
            .Attribute(BlockAttributeDefinition.WholeNumber("level", "级别", 2, 1, 6))
            .Content(BlockContent.Inline("text"))
            .Migrate(static (attrs, _) =>
            {
                attrs["level"] = 3;
                return attrs;
            })
            .RenderWith<HeadingBlock>());
        versioned.Freeze();
        var migrating = new CoreBlockRenderer(versioned);

        // 当前版本、没有 level：补定义里的缺省值 2
        Assert.Equal("<h2>甲</h2>\n", migrating.Render(BlockTree.Parse("""{ "blocks": [ { "type": "core/heading", "v": 2, "attrs": { "text": "甲" } } ] }""")).Value);
        Assert.Equal("<h5>甲</h5>\n", migrating.Render(BlockTree.Parse("""{ "blocks": [ { "type": "core/heading", "v": 2, "attrs": { "text": "甲", "level": 5 } } ] }""")).Value);

        // 没有 v 等于 v = 1，低于定义的 2：迁移函数把 level 改成 3
        Assert.Equal("<h3>甲</h3>\n", migrating.Render(BlockTree.Parse("""{ "blocks": [ { "type": "core/heading", "attrs": { "text": "甲", "level": 5 } } ] }""")).Value);
        Assert.Equal("<h3>甲</h3>\n", migrating.Render(BlockTree.Parse("""{ "blocks": [ { "type": "core/heading", "v": 1, "attrs": { "text": "甲", "level": 5 } } ] }""")).Value);

        // 属性类型对不上：这一块不输出，别的照样渲染
        Assert.Equal(
            "<p>乙</p>\n",
            migrating.Render(BlockTree.Parse("""{ "blocks": [ { "type": "core/heading", "attrs": { "text": [1] } }, { "type": "core/paragraph", "attrs": { "text": "乙" } } ] }""")).Value);

        // —— 步骤：经典区块按 WordPress 的自动分段输出 ——
        // 空行隔开的文字成段、段内换行成 <br>；块级元素与注释原样；可视化视图产出的 <p> 不再套一层
        Assert.Equal("<p>第一段<br>\n还是第一段</p>\n<p>第二段</p>\n", FreeformBlock.Autop("第一段\n还是第一段\n\n第二段"));
        Assert.Equal("<p>甲</p>\n<ul><li>一</li></ul>\n<p>乙</p>\n", FreeformBlock.Autop("<p>甲</p><ul><li>一</li></ul>乙"));
        Assert.Equal("", FreeformBlock.Autop("  \n "));
        var more = new RichTextSanitizer().SanitizeBlock("甲<!--more--><!--普通注释-->乙");
        Assert.Equal("甲<!--more-->乙", more);
        Assert.Equal("<p>甲<!--more-->乙</p>\n", FreeformBlock.Autop(more));

        // —— 步骤：经典正文短代码（含多段落容器与内嵌原子卡）全链路 Unautop 与渲染 ——
        var shortcodeRegistry = new NetPress.Blocks.Shortcodes.ShortcodeRegistry();
        var calls = new List<(string Tag, IReadOnlyDictionary<string, string> Attrs, IReadOnlyList<string> Args, string? Content)>();
        shortcodeRegistry.Add("t_embed", (tag, attrs, args, content, _) =>
        {
            calls.Add((tag, attrs, args, content));
            var slug = attrs.GetValueOrDefault("slug", "");
            return ValueTask.FromResult(new Html($"<div class=\"embed-card\" data-slug=\"{Html.Escape(slug)}\">{Html.Escape(slug)}</div>"));
        });
        shortcodeRegistry.Add("t_pay", async (tag, attrs, args, content, ctx) =>
        {
            calls.Add((tag, attrs, args, content));
            var inner = content ?? "";
            if (inner.Contains('[', StringComparison.Ordinal))
            {
                var nested = await new NetPress.Blocks.Shortcodes.ShortcodeRuntime(shortcodeRegistry).RenderAsync(inner, ctx);
                inner = nested.Value;
            }
            return new Html($"<section class=\"pay-box\" data-price=\"{Html.Escape(attrs.GetValueOrDefault("price", ""))}\">{inner}</section>");
        });
        shortcodeRegistry.Freeze();

        var ct = TestContext.Current.CancellationToken;
        var shortcodeRuntime = new NetPress.Blocks.Shortcodes.ShortcodeRuntime(shortcodeRegistry);
        var shortcodeContext = new BlockRenderContext(
            new Block { Type = "core/freeform" },
            new BlockDefinition { Name = "core/freeform", Title = "经典" },
            [],
            new Dictionary<string, object?>(),
            new ServiceCollection().BuildServiceProvider(),
            ct);

        // 1. 多段标题 + 列表 + 内嵌 [t_embed] 卡片：handler 收到的 content 首尾无孤立 </p> 或 <p>，渲染后 DOM 严格平衡
        const string multiBlockSource = """
            引子段落

            [t_pay "vip-only" id="p1" price="3" note="a\x22b\x5Dc\x5Cd"]

            <h3>隐藏标题</h3>

            第一段隐藏

            <ul>
            <li>要点一</li>
            </ul>

            [t_embed slug="demo-post"]

            [/t_pay]

            结尾段落
            """;
        var autopMulti = FreeformBlock.Autop(multiBlockSource);
        var renderedMulti = (await shortcodeRuntime.RenderAsync(autopMulti, shortcodeContext)).Value;
        Assert.Equal(2, calls.Count);
        Assert.Equal("t_pay", calls[0].Tag);
        Assert.Equal(["vip-only"], calls[0].Args);
        Assert.Equal("p1", calls[0].Attrs["id"]);
        Assert.Equal("3", calls[0].Attrs["price"]);
        Assert.Equal("a\"b]c\\d", calls[0].Attrs["note"]);
        Assert.DoesNotContain("</p>", calls[0].Content!.TrimStart()[..Math.Min(4, calls[0].Content!.TrimStart().Length)], StringComparison.Ordinal);
        Assert.DoesNotContain("<p>", calls[0].Content!.TrimEnd()[^Math.Min(3, calls[0].Content!.TrimEnd().Length)..], StringComparison.Ordinal);
        Assert.Equal("t_embed", calls[1].Tag);
        Assert.Null(calls[1].Content);

        using var parsedMulti = new AngleSharp.Html.Parser.HtmlParser().ParseDocument($"<body>{renderedMulti}</body>");
        Assert.Equal(2, parsedMulti.QuerySelectorAll("body > p").Length);
        Assert.NotNull(parsedMulti.QuerySelector("section.pay-box > h3"));
        Assert.NotNull(parsedMulti.QuerySelector("section.pay-box > ul > li"));
        Assert.NotNull(parsedMulti.QuerySelector("section.pay-box > div.embed-card[data-slug='demo-post']"));
        Assert.Null(parsedMulti.QuerySelector("p > section.pay-box"));
        Assert.Null(parsedMulti.QuerySelector("p > div.embed-card"));

        // 2. 单换行粘连与紧邻内容边界
        calls.Clear();
        var brEdgeRendered = (await shortcodeRuntime.RenderAsync(
            FreeformBlock.Autop("[t_pay price=\"5\"]\n甲\n\n乙\n[/t_pay]"),
            shortcodeContext)).Value;
        Assert.Equal("<section class=\"pay-box\" data-price=\"5\">\n<p>甲</p>\n<p>乙</p>\n</section>\n", brEdgeRendered);

        calls.Clear();
        var flushEdgeRendered = (await shortcodeRuntime.RenderAsync(
            FreeformBlock.Autop("[t_pay price=\"6\"]甲\n\n乙[/t_pay]"),
            shortcodeContext)).Value;
        Assert.Equal("<section class=\"pay-box\" data-price=\"6\">\n<p>甲</p>\n<p>乙</p>\n</section>\n", flushEdgeRendered);

        // 3. 单行紧凑配对、空配对、正文以右括号开头，以及代码示例中的闭标签保护
        calls.Clear();
        var compactRendered = (await shortcodeRuntime.RenderAsync(
            FreeformBlock.Autop("[t_pay]单行<strong>加粗</strong>[/t_pay]\n\n[t_pay][/t_pay]\n\n[t_pay]]abc[/t_pay]\n\n[t_pay]前文\n<pre><code>[/t_pay]</code></pre>\n后文[/t_pay]"),
            shortcodeContext)).Value;
        Assert.Equal("<section class=\"pay-box\" data-price=\"\">单行<strong>加粗</strong></section>\n<section class=\"pay-box\" data-price=\"\"></section>\n<section class=\"pay-box\" data-price=\"\">]abc</section>\n<section class=\"pay-box\" data-price=\"\">\n<p>前文</p>\n<pre><code>[/t_pay]</code></pre>\n<p>后文</p>\n</section>\n", compactRendered);
        Assert.Equal("", calls[1].Content);
        Assert.Equal("]abc", calls[2].Content);
        Assert.Contains("<code>[/t_pay]</code>", calls[3].Content, StringComparison.Ordinal);

        // 4. 行内短代码、双括号转义、带属性段落保留，长未闭合输入不超时
        calls.Clear();
        var inlineAndEscaped = FreeformBlock.Autop("前 [t_pay]甲[/t_pay] 后\n\n[[t_pay]]") + "\n<p class=\"has-text-align-center\">[t_pay]居中[/t_pay]</p>";
        var inlineRendered = (await shortcodeRuntime.RenderAsync(inlineAndEscaped, shortcodeContext)).Value;
        Assert.StartsWith("<p>前 <section class=\"pay-box\"", inlineRendered, StringComparison.Ordinal);
        Assert.Contains("<p>[t_pay]</p>", inlineRendered, StringComparison.Ordinal);
        Assert.Contains("<p class=\"has-text-align-center\"><section class=\"pay-box\"", inlineRendered, StringComparison.Ordinal);

        var longUnclosed = string.Concat(Enumerable.Repeat("[t_pay] ", 200)) + "正文";
        var unclosedResult = await shortcodeRuntime.RenderAsync(FreeformBlock.Autop(longUnclosed), shortcodeContext);
        Assert.Contains("正文", unclosedResult.Value, StringComparison.Ordinal);

        // —— 步骤：异步入口与同步入口一致 ——
        var grouped = BlockTree.Parse("""{ "blocks": [ { "type": "core/group", "attrs": { "lock": { "move": true, "remove": true }, "templateLock": "all" }, "children": [ { "type": "core/paragraph", "attrs": { "text": "甲", "lock": { "move": false, "remove": true } } } ] } ] }""");
        var plain = new CoreBlockRenderer();

        Assert.Equal(
            plain.Render(grouped).Value,
            (await plain.RenderAsync(grouped, cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal("<div class=\"np-group is-layout-flow np-layout-ZGVmYXVsdHx8fGNlbnRlcnx2YXIoLS1ucC1zdHlsZS1ibG9jay1nYXAsMS4ycmVtKXwwcHh8MHB4\">\n<p>甲</p>\n</div>\n", plain.Render(grouped).Value);
        Assert.True(plain.Render(BlockTree.Empty).IsEmpty);
    }
}

/// <summary>按定义清洗：富文本属性清洗、没有定义的区块不动、列表的旧 <c>items</c> 升级成子区块、代码源码不清洗、原始 HTML 按能力。</summary>
public sealed class BlockSanitizerDefinitionTests
{
    [Fact]
    public void 按定义清洗旧items升级代码源码不清洗原始HTML按能力()
    {
        // —— 步骤：按定义清洗富文本属性，没有定义的区块不动 ——
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Add("acme/card", b => b
            .Title("卡片")
            .Attribute(BlockAttributeDefinition.RichText("note", "备注"))
            .Attribute(BlockAttributeDefinition.Text("raw", "原文")));
        registry.Freeze();
        var sanitizer = new BlockSanitizer(new RichTextSanitizer(), registry);
        var tree = BlockTree.Parse("""
            {
              "v": 1,
              "blocks": [
                { "type": "acme/card", "attrs": { "note": "好<script>x()</script>", "raw": "<script>留着</script>" } },
                { "type": "acme/gone", "attrs": { "note": "<script>留着</script>" } },
                { "type": "core/button", "attrs": { "text": "按<b onclick=\"y()\">我</b>" } },
                { "type": "core/gallery", "attrs": { "caption": "图<script>x()</script>集" } }
              ]
            }
            """);

        var clean = sanitizer.Sanitize(tree, new SanitizeContext(AllowUnfilteredHtml: false));

        // 定义里的 richtext 属性清洗，别的属性与没有定义的区块原样
        Assert.Equal("好", clean.Blocks[0].GetString("note"));
        Assert.Equal("<script>留着</script>", clean.Blocks[0].GetString("raw"));
        Assert.Equal("<script>留着</script>", clean.Blocks[1].GetString("note"));
        Assert.Equal("按<b>我</b>", clean.Blocks[2].GetString("text"));
        Assert.Equal("图集", clean.Blocks[3].GetString("caption"));

        // 幂等：干净的树原样返回同一个实例
        Assert.Same(clean, sanitizer.Sanitize(clean, new SanitizeContext(AllowUnfilteredHtml: false)));

        // —— 步骤：嵌套锁定属性经过清洗与保存格式往返仍保留，子区块照常清洗 ——
        var locked = BlockTree.Parse("""
            {
              "blocks": [
                {
                  "type": "core/group",
                  "attrs": { "lock": { "move": true, "remove": false }, "templateLock": "all" },
                  "children": [
                    {
                      "type": "core/columns",
                      "attrs": { "templateLock": "insert" },
                      "children": [
                        {
                          "type": "core/column",
                          "attrs": { "templateLock": false },
                          "children": [
                            { "type": "core/paragraph", "attrs": { "text": "好<script>x()</script>", "lock": { "move": false, "remove": true } } }
                          ]
                        }
                      ]
                    }
                  ]
                }
              ]
            }
            """);
        var restored = BlockTree.Parse(sanitizer.Sanitize(locked, new SanitizeContext(AllowUnfilteredHtml: false)).ToJson());
        var group = Assert.Single(restored.Blocks);
        var columns = Assert.Single(group.Children);
        var column = Assert.Single(columns.Children);
        var paragraph = Assert.Single(column.Children);

        Assert.True(group.Attrs!.Value.GetProperty("lock").GetProperty("move").GetBoolean());
        Assert.False(group.Attrs!.Value.GetProperty("lock").GetProperty("remove").GetBoolean());
        Assert.Equal("all", group.GetString("templateLock"));
        Assert.Equal("insert", columns.GetString("templateLock"));
        Assert.False(column.Attrs!.Value.GetProperty("templateLock").GetBoolean());
        Assert.False(paragraph.Attrs!.Value.GetProperty("lock").GetProperty("move").GetBoolean());
        Assert.True(paragraph.Attrs!.Value.GetProperty("lock").GetProperty("remove").GetBoolean());
        Assert.Equal("好", paragraph.GetString("text"));

        // —— 步骤：列表的旧 items 升级成子区块，渲染器仍认 items ——
        var plain = new BlockSanitizer(new RichTextSanitizer());
        var listTree = BlockTree.Parse("""
            {
              "v": 1,
              "blocks": [
                {
                  "id": "l",
                  "type": "core/list",
                  "attrs": { "ordered": true, "items": [ "甲<b onclick=\"x()\">乙</b>", "丙", 7 ] },
                  "children": [ { "type": "core/list-item", "attrs": { "text": "丁" } } ]
                }
              ]
            }
            """);

        // 渲染器照旧认 items（老内容在升级前就能正常显示）
        Assert.Equal(
            "<ol>\n<li>甲<b onclick=\"x()\">乙</b></li>\n<li>丙</li>\n<li></li>\n<li>丁</li>\n</ol>\n",
            new CoreBlockRenderer().Render(listTree).Value);

        var cleanList = plain.Sanitize(listTree, new SanitizeContext(AllowUnfilteredHtml: false));
        var list = cleanList.Blocks[0];

        Assert.Equal("l", list.Id);
        Assert.False(list.Attrs!.Value.TryGetProperty("items", out _));
        Assert.True(list.Attrs!.Value.GetProperty("ordered").GetBoolean());
        Assert.Equal(["甲<b>乙</b>", "丙", "", "丁"], list.Children.Select(static c => c.GetString("text")));
        Assert.All(list.Children, static c => Assert.Equal("core/list-item", c.Type));

        // 升级之后渲染结果一样（少了 onclick），再清洗一次不再变化
        Assert.Equal("<ol>\n<li>甲<b>乙</b></li>\n<li>丙</li>\n<li></li>\n<li>丁</li>\n</ol>\n", new CoreBlockRenderer().Render(cleanList).Value);
        Assert.Same(cleanList, plain.Sanitize(cleanList, new SanitizeContext(AllowUnfilteredHtml: false)));

        // —— 步骤：代码区块的源码不清洗，原始 HTML 按能力 ——
        var codeTree = BlockTree.Parse("""
            {
              "v": 1,
              "blocks": [
                { "type": "core/code", "attrs": { "text": "<script>alert(1)</script>" } },
                { "type": "core/html", "attrs": { "html": "<div>x</div><script>z()</script>", "lock": { "move": true, "remove": true } } }
              ]
            }
            """);

        var filtered = plain.Sanitize(codeTree, new SanitizeContext(AllowUnfilteredHtml: false));
        Assert.Equal("<script>alert(1)</script>", filtered.Blocks[0].GetString("text"));
        Assert.Equal("<div>x</div>", filtered.Blocks[1].GetString("html"));

        var trusted = plain.Sanitize(codeTree, new SanitizeContext(AllowUnfilteredHtml: true));
        Assert.Equal("<div>x</div><script>z()</script>", trusted.Blocks[1].GetString("html"));

        // —— 步骤：属性名大小写变体不能绕过清洗，历史未清洗数据渲染时也不得被大小写不敏感反序列化 ——
        var caseVariantTree = BlockTree.Parse("""
            {
              "v": 1,
              "blocks": [
                { "type": "core/paragraph", "attrs": { "text": "安全", "Text": "<img src=x onerror=alert(1)>" } },
                { "type": "core/html", "attrs": { "Html": "<script>alert(2)</script>" } },
                { "type": "core/table", "attrs": { "rows": [ { "cells": ["<b>好</b>"], "Cells": ["<img src=x onerror=alert(3)>"] } ] } }
              ]
            }
            """);
        var sanitizedCaseVariant = plain.Sanitize(caseVariantTree, new SanitizeContext(AllowUnfilteredHtml: false));
        Assert.False(sanitizedCaseVariant.Blocks[0].Attrs!.Value.TryGetProperty("Text", out _));
        Assert.False(sanitizedCaseVariant.Blocks[1].Attrs!.Value.TryGetProperty("Html", out _));
        Assert.False(sanitizedCaseVariant.Blocks[2].Attrs!.Value.GetProperty("rows")[0].TryGetProperty("Cells", out _));
        var renderer = new CoreBlockRenderer();
        foreach (var renderedHtml in new[] { renderer.Render(sanitizedCaseVariant).Value, renderer.Render(caseVariantTree).Value })
        {
            Assert.DoesNotContain("onerror", renderedHtml, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<script>", renderedHtml, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("安全", renderedHtml, StringComparison.Ordinal);
        }
    }
}
