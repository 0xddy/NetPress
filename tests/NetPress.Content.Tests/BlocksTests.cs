using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Kernel.Shells;
using NuGet.Versioning;

namespace NetPress.Contents.Tests;

public sealed class BlockRegistryTests
{
    private static readonly PluginContext Acme = new("acme.cards", SemanticVersion.Parse("1.0.0"), "", false);

    [Fact]
    public void 登记规则名字标题版本属性与内容模型()
    {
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
    }

    [Fact]
    public void 重复登记失败移除有效条目记到插件名下冻结后只读()
    {
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        var core = registry.All.Count;

        // 同名登记两次
        Assert.Contains("已由 netpress 登记", Assert.Throws<InvalidOperationException>(() => registry.Add("core/paragraph", b => b.Title("段落"))).Message, StringComparison.Ordinal);

        // 核心区块也能移除
        Assert.True(registry.Remove("core/table"));
        Assert.False(registry.Remove("core/table"));
        Assert.Null(registry.Find("core/table"));
        Assert.Equal(core - 1, registry.All.Count);

        // 插件视图把条目记到插件名下
        var plugin = (IBlockRegistry)registry.ForPlugin(Acme);
        plugin.Add("acme/card", b => b.Title("卡片"));
        Assert.Equal("acme.cards", registry.Find("acme/card")!.PluginId);
        Assert.Equal("netpress", registry.Find("core/paragraph")!.PluginId);

        registry.Freeze();
        Assert.Contains("已冻结", Assert.Throws<InvalidOperationException>(() => registry.Add("acme/other", b => b.Title("别的"))).Message, StringComparison.Ordinal);
        Assert.Contains("已冻结", Assert.Throws<InvalidOperationException>(() => registry.Remove("core/paragraph")).Message, StringComparison.Ordinal);
    }
}

public sealed class CoreBlockDefinitionTests
{
    /// <summary>
    /// 编辑器侧镜像 client/editor/src/schema/definitions.ts 里的 12 个区块：属性名、JSON 类型名、缺省值（JSON 文本，null 表示没有缺省）。
    /// 服务端多出来的属性（dropCap、link、…）在下面单独核对。
    /// </summary>
    private static readonly (string Block, string Attribute, string Type, string? Default)[] Mirror =
    [
        ("core/paragraph", "text", "richtext", "\"\""),
        ("core/paragraph", "align", "enum", "\"left\""),
        ("core/heading", "text", "richtext", "\"\""),
        ("core/heading", "level", "integer", "2"),
        ("core/heading", "align", "enum", "\"left\""),
        ("core/list", "ordered", "boolean", "false"),
        ("core/list", "start", "integer", "1"),
        ("core/list-item", "text", "richtext", "\"\""),
        ("core/quote", "text", "richtext", "\"\""),
        ("core/quote", "citation", "richtext", "\"\""),

        // 代码的 text 在镜像里是 string，服务端声明成 richtext 才满足注册表的内容模型规则；渲染时整段编码、保存时不清洗
        ("core/code", "text", "richtext", "\"\""),
        ("core/code", "language", "string", "\"\""),
        ("core/image", "media", "media", null),
        ("core/image", "src", "url", "\"\""),
        ("core/image", "alt", "string", "\"\""),
        ("core/image", "caption", "richtext", "\"\""),
        ("core/image", "width", "integer", null),
        ("core/image", "height", "integer", null),
        ("core/image", "align", "enum", "\"none\""),
        ("core/html", "html", "string", "\"\""),
        ("core/columns", "verticalAlign", "enum", "\"top\""),
        ("core/column", "width", "string", "\"\""),
        ("core/group", "tagName", "enum", "\"div\""),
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
    public void 十九个核心区块的名字标题分类与渲染方式()
    {
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);

        Assert.Equal(19, registry.All.Count);
        Assert.Equal(CoreBlocks.Names, registry.All.Select(static d => d.Name).ToList());
        Assert.All(registry.All, static d => Assert.False(string.IsNullOrWhiteSpace(d.Title)));
        Assert.All(registry.All, static d => Assert.Contains(d.Category, new[] { "text", "media", "design", "embed" }, StringComparer.Ordinal));
        Assert.All(registry.All, static d => Assert.Equal("netpress", d.PluginId));

        // 19 个全部有 C# 渲染器（第 3 周把图集、视频、嵌入、表格、按钮组、按钮也补齐了；经典编辑器的 core/freeform 后加），没有一个是「不渲染」
        Assert.Equal(
            CoreBlocks.Names.Order(StringComparer.Ordinal),
            registry.All.Where(static d => d.Render.Kind == BlockRenderKind.Renderer).Select(static d => d.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(registry.All, static d => d.Render.Kind != BlockRenderKind.Renderer);
    }

    [Fact]
    public void 属性与编辑器镜像一致()
    {
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);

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
        Assert.Equal(["text", "align", "dropCap"], registry.Find("core/paragraph")!.Attributes.Select(static a => a.Name));
        Assert.Equal(["media", "src", "alt", "caption", "width", "height", "align", "link", "size"], registry.Find("core/image")!.Attributes.Select(static a => a.Name));

        // 约束
        var level = registry.Find("core/heading")!.Attribute("level")!;
        Assert.Equal(1, level.Min);
        Assert.Equal(6, level.Max);
        Assert.Equal(0, registry.Find("core/list")!.Attribute("start")!.Min);
        var columns = registry.Find("core/gallery")!.Attribute("columns")!;
        Assert.Equal((1, 8), (columns.Min, columns.Max));
        Assert.Equal(BlockAttributeType.Media, registry.Find("core/gallery")!.Attribute("items")!.Items);
        Assert.Equal(BlockAttributeType.Record, registry.Find("core/table")!.Attribute("rows")!.Items);
    }

    [Fact]
    public void 内容模型与父区块与编辑器镜像一致()
    {
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);

        Assert.Equal(BlockContentKind.Inline, registry.Find("core/paragraph")!.Content.Kind);
        Assert.Equal("text", registry.Find("core/paragraph")!.Content.Attribute);
        Assert.Equal(["core/list-item"], registry.Find("core/list")!.Content.Allowed);
        Assert.Equal(BlockContentKind.TextBlocks, registry.Find("core/list-item")!.Content.Kind);
        Assert.Equal(["core/list"], registry.Find("core/list-item")!.Content.Allowed);
        Assert.Equal(["core/list"], registry.Find("core/list-item")!.Parent);
        Assert.Equal(["core/paragraph", "core/list"], registry.Find("core/quote")!.Content.Allowed);
        Assert.Equal(BlockContentKind.None, registry.Find("core/image")!.Content.Kind);
        Assert.Equal(["core/column"], registry.Find("core/columns")!.Content.Allowed);
        Assert.Equal(["core/columns"], registry.Find("core/column")!.Parent);
        Assert.Empty(registry.Find("core/column")!.Content.Allowed);
        Assert.Equal(["core/buttons"], registry.Find("core/button")!.Parent);

        // supports
        Assert.True(registry.Find("core/heading")!.Supports.Anchor);
        Assert.Equal(["left", "center", "right", "wide", "full"], registry.Find("core/image")!.Supports.Align);
        Assert.Equal(["wide", "full"], registry.Find("core/columns")!.Supports.Align);
        var group = registry.Find("core/group")!.Supports;
        Assert.Equal((true, true, true, true), (group.BackgroundColor, group.TextColor, group.Padding, group.Anchor));
        Assert.All(registry.All, static d => Assert.True(d.Supports.ClassName));
    }
}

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
    public void 补缺省值只补缺的不动已有的也不动没声明的()
    {
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        var paragraph = registry.Find("core/paragraph")!;

        var filled = BlockSchema.ApplyDefaults(paragraph, Parse("""{ "text": "甲", "extra": 1 }"""));
        Assert.Equal("甲", filled.GetProperty("text").GetString());
        Assert.Equal("left", filled.GetProperty("align").GetString());
        Assert.False(filled.GetProperty("dropCap").GetBoolean());
        Assert.Equal(1, filled.GetProperty("extra").GetInt32());

        // 没有属性、不是对象时也补
        Assert.Equal("left", BlockSchema.ApplyDefaults(paragraph, null).GetProperty("align").GetString());
        Assert.Equal("left", BlockSchema.ApplyDefaults(paragraph, Parse("3")).GetProperty("align").GetString());

        // 没有缺省值的属性不会凭空出现
        var image = BlockSchema.ApplyDefaults(registry.Find("core/image")!, null);
        Assert.False(image.TryGetProperty("width", out _));
        Assert.False(image.TryGetProperty("media", out _));

        // 不用补时原样返回
        var complete = BlockSchema.ApplyDefaults(paragraph, Parse("""{ "text": "甲", "align": "center", "dropCap": true }"""));
        Assert.True(complete.GetProperty("dropCap").GetBoolean());
        Assert.Empty(BlockSchema.ApplyDefaults(registry.Find("core/separator")!, null).EnumerateObject());
    }

    [Fact]
    public void 校验通过的属性不报错()
    {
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
    }

    [Fact]
    public void 校验每条规则各有一个反例()
    {
        var attrs = Parse("""
            {
              "plain": "甲乙丙丁", "slug": "ABC", "level": 9, "ratio": 2, "flag": "是", "align": "middle",
              "ids": [1, "x"], "meta": [1], "text": 5, "poster": 0, "event": -1,
              "bg": "Accent 1", "link": "javascript:alert(1)"
            }
            """);

        var errors = BlockSchema.Validate(Everything, attrs).ToDictionary(static e => e.Attribute, static e => e.Message, StringComparer.Ordinal);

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

    [Fact]
    public void 迁移按版本调用迁移函数没有函数就只盖版本号()
    {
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

    internal static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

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
    public void 读示例清单成区块定义()
    {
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
        Assert.Equal(["contentId"], definition.UsesContext);
        Assert.Equal(["attrs"], definition.Cache!.Vary);
        Assert.Equal(["content:{attrs.event}"], definition.Cache!.Tags);
        Assert.Equal(BlockRenderKind.Liquid, definition.Render.Kind);
        Assert.Equal(Path.Combine("plugins", "acme", "blocks", "event-card", "render.liquid"), definition.Render.Template);
        Assert.Equal("event-card.css", definition.Style);
        Assert.Null(definition.Editor);
        Assert.Null(definition.ViewModule);
        Assert.Empty(definition.Variations);
    }

    [Fact]
    public void 内容模型与变体()
    {
        var definition = BlockManifestReader.Read("""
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

        Assert.Equal(BlockContentKind.TextBlocks, definition.Content.Kind);
        Assert.Equal("text", definition.Content.Attribute);
        Assert.Equal(["core/paragraph"], definition.Content.Allowed);
        Assert.Equal(["core/group"], definition.Parent);
        Assert.Equal(["noteId"], definition.ProvidesContext);
        var variation = Assert.Single(definition.Variations);
        Assert.Equal(("warn", "警示", "alert"), (variation.Name, variation.Title, variation.Icon));
        Assert.Equal("注意", variation.Attributes.GetProperty("text").GetString());
        Assert.Equal(BlockRenderKind.None, definition.Render.Kind);

        // 没有 render 的清单进注册表也不报错
        var registry = new BlockRegistry();
        registry.Add(definition);
        Assert.NotNull(registry.Find("acme/note"));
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
    [InlineData("{ oops", "不是合法的 JSON")]
    public void 坏清单报错并带上路径(string json, string expected)
    {
        var error = Assert.Throws<BlockManifestException>(() => BlockManifestReader.Read(json, Path.Combine("plugins", "acme", "blocks", "card")));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.Equal(Path.Combine("plugins", "acme", "blocks", "card", "block.json"), error.Path);
        Assert.StartsWith(error.Path, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 扫插件目录登记清单坏的跳过不影响建站()
    {
        var root = Path.Combine(Path.GetTempPath(), "netpress-tests", $"blocks-{Guid.NewGuid():N}");
        try
        {
            Write(root, "card", """
                {
                  "name": "acme/card",
                  "title": "卡片",
                  "attributes": { "title": { "type": "string", "default": "" } },
                  "render": "render.liquid"
                }
                """);
            Write(root, "broken", """{ "name": "NOPE", "title": "坏的" }""");
            Write(root, "clash", """{ "name": "core/paragraph", "title": "抢名字" }""");

            var registries = new RegistrySet();
            var plugin = new PluginContext("acme.cards", SemanticVersion.Parse("1.2.3"), root, false);
            using var host = new ServiceCollection().BuildServiceProvider();
            new BlockRegistryContributor().AddRegistries(registries, new ShellBuildContext(null!, [plugin], host));

            var registry = registries.Get<IBlockRegistry>();
            var card = registry.Find("acme/card");
            Assert.NotNull(card);
            Assert.Equal("acme.cards", card.PluginId);
            Assert.Equal(Path.Combine(root, "blocks", "card", "render.liquid"), card.Render.Template);

            // 核心区块照样在，抢名字的与名字不合法的都被跳过
            Assert.Equal(20, registry.All.Count);
            Assert.Equal("netpress", registry.Find("core/paragraph")!.PluginId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void Write(string root, string name, string json)
    {
        var directory = Path.Combine(root, "blocks", name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "block.json"), json);
    }
}

public sealed class BlockDispatcherTests
{
    [Fact]
    public void 按定义分发没有定义与不渲染的区块都不输出()
    {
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

        // SupportedTypes 跟着注册表走
        Assert.DoesNotContain("core/separator", renderer.SupportedTypes);
        Assert.Contains("core/paragraph", renderer.SupportedTypes);
        Assert.Equal(18, renderer.SupportedTypes.Count);
        Assert.Equal(19, new CoreBlockRenderer().SupportedTypes.Count);
    }

    [Fact]
    public void 经典区块按WordPress的自动分段输出()
    {
        // 空行隔开的文字成段、段内换行成 <br>；块级元素与注释原样；可视化视图产出的 <p> 不再套一层
        Assert.Equal("<p>第一段<br>\n还是第一段</p>\n<p>第二段</p>\n", FreeformBlock.Autop("第一段\n还是第一段\n\n第二段"));
        Assert.Equal("<p>甲</p>\n<ul><li>一</li></ul>\n<p>乙</p>\n", FreeformBlock.Autop("<p>甲</p><ul><li>一</li></ul>乙"));
        Assert.Equal("", FreeformBlock.Autop("  \n "));
    }

    [Fact]
    public void 渲染前补缺省值与迁移属性读不出来的区块不输出()
    {
        var registry = new BlockRegistry();
        CoreBlocks.Register(registry);
        registry.Remove("core/heading");
        registry.Add("core/heading", b => b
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
        registry.Freeze();
        var renderer = new CoreBlockRenderer(registry);

        // 当前版本、没有 level：补定义里的缺省值 2
        Assert.Equal("<h2>甲</h2>\n", renderer.Render(BlockTree.Parse("""{ "blocks": [ { "type": "core/heading", "v": 2, "attrs": { "text": "甲" } } ] }""")).Value);
        Assert.Equal("<h5>甲</h5>\n", renderer.Render(BlockTree.Parse("""{ "blocks": [ { "type": "core/heading", "v": 2, "attrs": { "text": "甲", "level": 5 } } ] }""")).Value);

        // 没有 v 等于 v = 1，低于定义的 2：迁移函数把 level 改成 3
        Assert.Equal("<h3>甲</h3>\n", renderer.Render(BlockTree.Parse("""{ "blocks": [ { "type": "core/heading", "attrs": { "text": "甲", "level": 5 } } ] }""")).Value);
        Assert.Equal("<h3>甲</h3>\n", renderer.Render(BlockTree.Parse("""{ "blocks": [ { "type": "core/heading", "v": 1, "attrs": { "text": "甲", "level": 5 } } ] }""")).Value);

        // 属性类型对不上：这一块不输出，别的照样渲染
        Assert.Equal(
            "<p>乙</p>\n",
            renderer.Render(BlockTree.Parse("""{ "blocks": [ { "type": "core/heading", "attrs": { "text": [1] } }, { "type": "core/paragraph", "attrs": { "text": "乙" } } ] }""")).Value);
    }

    [Fact]
    public async Task 异步入口与同步入口一致()
    {
        var tree = BlockTree.Parse("""{ "blocks": [ { "type": "core/group", "children": [ { "type": "core/paragraph", "attrs": { "text": "甲" } } ] } ] }""");
        var renderer = new CoreBlockRenderer();

        Assert.Equal(
            renderer.Render(tree).Value,
            (await renderer.RenderAsync(tree, cancellationToken: TestContext.Current.CancellationToken)).Value);
        Assert.Equal("<div class=\"np-group\">\n<p>甲</p>\n</div>\n", renderer.Render(tree).Value);
        Assert.True(renderer.Render(BlockTree.Empty).IsEmpty);
    }
}

public sealed class BlockSanitizerDefinitionTests
{
    [Fact]
    public void 按定义清洗富文本属性没有定义的区块不动()
    {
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
    }

    [Fact]
    public void 列表的旧items升级成子区块渲染器仍认items()
    {
        var sanitizer = new BlockSanitizer(new RichTextSanitizer());
        var tree = BlockTree.Parse("""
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
            new CoreBlockRenderer().Render(tree).Value);

        var clean = sanitizer.Sanitize(tree, new SanitizeContext(AllowUnfilteredHtml: false));
        var list = clean.Blocks[0];

        Assert.Equal("l", list.Id);
        Assert.False(list.Attrs!.Value.TryGetProperty("items", out _));
        Assert.True(list.Attrs!.Value.GetProperty("ordered").GetBoolean());
        Assert.Equal(["甲<b>乙</b>", "丙", "", "丁"], list.Children.Select(static c => c.GetString("text")));
        Assert.All(list.Children, static c => Assert.Equal("core/list-item", c.Type));

        // 升级之后渲染结果一样（少了 onclick），再清洗一次不再变化
        Assert.Equal("<ol>\n<li>甲<b>乙</b></li>\n<li>丙</li>\n<li></li>\n<li>丁</li>\n</ol>\n", new CoreBlockRenderer().Render(clean).Value);
        Assert.Same(clean, sanitizer.Sanitize(clean, new SanitizeContext(AllowUnfilteredHtml: false)));
    }

    [Fact]
    public void 代码区块的源码不清洗原始HTML按能力()
    {
        var sanitizer = new BlockSanitizer(new RichTextSanitizer());
        var tree = BlockTree.Parse("""
            {
              "v": 1,
              "blocks": [
                { "type": "core/code", "attrs": { "text": "<script>alert(1)</script>" } },
                { "type": "core/html", "attrs": { "html": "<div>x</div><script>z()</script>" } }
              ]
            }
            """);

        var filtered = sanitizer.Sanitize(tree, new SanitizeContext(AllowUnfilteredHtml: false));
        Assert.Equal("<script>alert(1)</script>", filtered.Blocks[0].GetString("text"));
        Assert.Equal("<div>x</div>", filtered.Blocks[1].GetString("html"));

        var trusted = sanitizer.Sanitize(tree, new SanitizeContext(AllowUnfilteredHtml: true));
        Assert.Equal("<div>x</div><script>z()</script>", trusted.Blocks[1].GetString("html"));
    }
}
