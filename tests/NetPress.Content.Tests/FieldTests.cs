using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents.Fields;
using NetPress.Data;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

/// <summary>活动类型：把核心字段类型都用上；另注册一个工作流状态。</summary>
public sealed class EventsPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.ContentTypes.Add("event", t => t
            .Label("活动")
            .Supports(ContentFeature.Title | ContentFeature.Body)
            .Public("/events/{slug}")
            .Fields(f => f
                .DateTime("starts_at", "开始时间", required: true, indexed: true)
                .Date("on_date", "日期", indexed: true)
                .Text("venue", "地点", indexed: true, maxLength: 20)
                .Integer("capacity", "名额", indexed: true, min: 0, max: 100_000)
                .Decimal("price", "票价", indexed: true, min: 0)
                .Boolean("featured", "推荐", indexed: true, defaultValue: false)
                .Select("kind", "形式", ["talk", "workshop"], indexed: true)
                .Select("tags", "标签", ["a", "b", "c"], indexed: true, multiple: true)
                .Relation("speakers", "讲者", targetType: "post", indexed: true, multiple: true)
                .Media("poster", "海报", indexed: true)
                .Email("contact", "联系邮箱", indexed: true)
                .Url("site", "网址")
                .Color("color", "主色")
                .RichText("notes", "备注")
                .Textarea("plain", "纯文本")));
        shell.ContentStatuses.Add(new ContentStatusDefinition("legal-review", "法务审核中", IsPublic: false));
    }
}

public sealed class FieldTypeTests
{
    private static readonly FieldTypeRegistry Registry = CreateRegistry();

    private static FieldTypeRegistry CreateRegistry()
    {
        var registry = new FieldTypeRegistry();
        foreach (var type in CoreFieldTypes.Create())
        {
            registry.Add(type);
        }

        return registry;
    }

    [Theory]
    [InlineData(FieldTypes.Integer, "\"12\"", "12", "12")]
    [InlineData(FieldTypes.Integer, "12", "12", "12")]
    [InlineData(FieldTypes.Decimal, "\"1.50\"", "1.50", "1.50")]
    [InlineData(FieldTypes.Boolean, "\"true\"", "True", "1")]
    [InlineData(FieldTypes.Boolean, "false", "False", "0")]
    [InlineData(FieldTypes.DateTime, "\"2026-11-01T19:00:00+08:00\"", "2026-11-01T19:00:00.0000000+08:00", "2026-11-01T11:00:00.0000000+00:00")]
    [InlineData(FieldTypes.DateTime, "\"2026-11-01 19:00\"", "2026-11-01T19:00:00.0000000+00:00", "2026-11-01T19:00:00.0000000+00:00")]
    [InlineData(FieldTypes.Date, "\"2026-11-01\"", "2026-11-01", "2026-11-01T00:00:00.0000000+00:00")]
    [InlineData(FieldTypes.Email, "\" Someone@Example.com \"", "Someone@Example.com", "someone@example.com")]
    [InlineData(FieldTypes.Color, "\"#ABCDEF\"", "#abcdef", null)]
    [InlineData(FieldTypes.Url, "\"https://example.com/a?b=1\"", "https://example.com/a?b=1", null)]
    [InlineData(FieldTypes.Text, "\"地点\"", "地点", "地点")]
    [InlineData(FieldTypes.Media, "7", "7", "7")]
    public void 核心字段类型归一化并产出索引值(string type, string input, string expected, string? indexed)
    {
        var fieldType = Registry.Find(type)!;
        var definition = new FieldDefinition { Name = "f", Label = "字段", Type = type, Indexed = true };
        var errors = new List<string>();

        var normalized = fieldType.Normalize(Parse(input), new FieldContext(definition, "t"), errors);

        Assert.Empty(errors);
        Assert.Equal(expected, normalized.ToString());
        var values = fieldType.IndexValues(normalized, new FieldContext(definition, "t")).ToList();
        if (indexed is null)
        {
            Assert.Empty(values);
            Assert.Equal(FieldIndexKind.None, fieldType.IndexKind);
        }
        else
        {
            var value = Assert.Single(values);
            var text = fieldType.IndexKind switch
            {
                FieldIndexKind.Text => value.Text,
                FieldIndexKind.Number => value.Number?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                FieldIndexKind.Time => value.Time?.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                FieldIndexKind.Reference => value.Reference?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => null,
            };
            Assert.Equal(indexed, text);
        }
    }

    [Theory]
    [InlineData(FieldTypes.Integer, "\"abc\"", "必须是整数")]
    [InlineData(FieldTypes.Integer, "1.5", "必须是整数")]
    [InlineData(FieldTypes.Decimal, "true", "必须是数字")]
    [InlineData(FieldTypes.Boolean, "\"yes\"", "必须是布尔值")]
    [InlineData(FieldTypes.DateTime, "\"明天\"", "ISO 8601")]
    [InlineData(FieldTypes.Date, "\"2026/11/01\"", "yyyy-MM-dd")]
    [InlineData(FieldTypes.Email, "\"not-an-email\"", "邮箱")]
    [InlineData(FieldTypes.Url, "\"javascript:alert(1)\"", "http")]
    [InlineData(FieldTypes.Url, "\"/relative\"", "http")]
    [InlineData(FieldTypes.Color, "\"red\"", "#rrggbb")]
    [InlineData(FieldTypes.Media, "0", "媒体 ID")]
    [InlineData(FieldTypes.Text, "12", "文本")]
    public void 核心字段类型拒绝坏值(string type, string input, string message)
    {
        var fieldType = Registry.Find(type)!;
        var definition = new FieldDefinition { Name = "f", Label = "字段", Type = type };
        var errors = new List<string>();

        fieldType.Normalize(Parse(input), new FieldContext(definition, "t"), errors);

        var error = Assert.Single(errors);
        Assert.StartsWith("字段（f）", error, StringComparison.Ordinal);
        Assert.Contains(message, error, StringComparison.Ordinal);
    }

    [Fact]
    public void 范围长度选项与关联目标按设置校验()
    {
        var context = new FieldContext(new FieldDefinition { Name = "n", Label = "数", Type = FieldTypes.Integer, Settings = Parse("""{ "min": 1, "max": 10 }""") }, "t");
        var errors = new List<string>();
        Registry.Find(FieldTypes.Integer)!.Normalize(Parse("11"), context, errors);
        Registry.Find(FieldTypes.Integer)!.Normalize(Parse("0"), context, errors);
        Assert.Equal(["数（n）不能大于 10", "数（n）不能小于 1"], errors);

        errors.Clear();
        var text = new FieldContext(new FieldDefinition { Name = "s", Label = "串", Type = FieldTypes.Text, Settings = Parse("""{ "maxLength": 3 }""") }, "t");
        Registry.Find(FieldTypes.Text)!.Normalize(Parse("\"四个字符\""), text, errors);
        Assert.Equal(["串（s）最多 3 个字符"], errors);

        errors.Clear();
        var select = new FieldContext(new FieldDefinition { Name = "k", Label = "类", Type = FieldTypes.Select, Settings = Parse("""{ "options": ["a", "b"], "multiple": true }""") }, "t");
        Registry.Find(FieldTypes.Select)!.Normalize(Parse("""["a", "z"]"""), select, errors);
        Registry.Find(FieldTypes.Select)!.Normalize(Parse("\"a\""), select, errors);
        Assert.Equal(["类（k）的值「z」不在可选项里", "类（k）必须是选项数组"], errors);
        var multi = Registry.Find(FieldTypes.Select)!.IndexValues(Parse("""["a", "b"]"""), select).Select(static v => v.Text).ToList();
        Assert.Equal(["a", "b"], multi);

        errors.Clear();
        var relation = new FieldContext(new FieldDefinition { Name = "r", Label = "关", Type = FieldTypes.Relation, Settings = Parse("""{ "target": "post" }""") }, "t");
        Registry.Find(FieldTypes.Relation)!.Normalize(Parse("""{ "type": "page", "id": 3 }"""), relation, errors);
        Registry.Find(FieldTypes.Relation)!.Normalize(Parse("""{ "type": "post" }"""), relation, errors);
        Registry.Find(FieldTypes.Relation)!.Normalize(Parse("""[{ "type": "post", "id": 3 }]"""), relation, errors);
        Assert.Equal(["关（r）只能关联 post，不能关联 page", "关（r）的关联必须是 { \"type\": \"...\", \"id\": n }", "关（r）必须是一个关联对象"], errors);
        var reference = Assert.Single(Registry.Find(FieldTypes.Relation)!.IndexValues(Parse("""{ "type": "post", "id": 3 }"""), relation));
        Assert.Equal(3, reference.Reference);
    }

    [Fact]
    public void 校验器拒绝未声明字段补默认值并要求必填()
    {
        var type = new ContentTypeBuilder(new ContentTypeDefinition { Name = "event", Label = "活动" }).Fields(f => f
            .DateTime("starts_at", "开始时间", required: true)
            .Boolean("featured", "推荐", defaultValue: false)
            .Integer("capacity", "名额")
            .Textarea("plain", "纯文本")
            .RichText("notes", "备注")).Definition;
        var validator = new FieldValidator(Registry, new RichTextSanitizer());

        var missing = validator.Validate(type, new Dictionary<string, JsonElement>());
        Assert.Equal(["开始时间（starts_at）是必填的"], missing.Errors);

        var unknown = validator.Validate(type, Fields(("starts_at", "\"2026-11-01T19:00:00Z\""), ("nope", "1"), ("capacity", "\"x\"")));
        Assert.Equal(["内容类型 event 没有声明字段「nope」", "名额（capacity）必须是整数"], unknown.Errors);

        var ok = validator.Validate(type, Fields(("starts_at", "\"2026-11-01T19:00:00Z\""), ("capacity", "\"12\""), ("notes", "\"<p>好</p><script>x()</script><b onclick=\\\"y()\\\">粗</b>\""), ("plain", "null")));
        Assert.Empty(ok.Errors);
        Assert.Equal("2026-11-01T19:00:00.0000000+00:00", ok.Fields["starts_at"].GetString());
        Assert.Equal(12, ok.Fields["capacity"].GetInt32());
        Assert.False(ok.Fields["featured"].GetBoolean());
        Assert.Equal("<p>好</p><b>粗</b>", ok.Fields["notes"].GetString());
        Assert.False(ok.Fields.ContainsKey("plain"));
    }

    internal static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    internal static Dictionary<string, JsonElement> Fields(params (string Name, string Json)[] fields) =>
        fields.ToDictionary(static f => f.Name, static f => Parse(f.Json), StringComparer.Ordinal);
}

public sealed class SanitizerTests
{
    private readonly RichTextSanitizer _sanitizer = new();

    [Fact]
    public void 行内白名单去掉脚本事件与危险协议保留文本与安全链接()
    {
        var html = "<b>粗</b><script>alert(1)</script><em onclick=\"x()\">强调</em><a href=\"javascript:alert(1)\">坏</a> "
                 + "<a href=\"https://a.b/c?d=1&e=2\" target=\"_blank\">好</a><p>段</p><style>p{}</style><img src=\"/a.png\"> &amp; &lt;b&gt;";

        var clean = _sanitizer.SanitizeInline(html);

        Assert.Equal("<b>粗</b><em>强调</em><a>坏</a> <a href=\"https://a.b/c?d=1&amp;e=2\" target=\"_blank\" rel=\"noopener noreferrer\">好</a>段 &amp; &lt;b&gt;", clean);
        Assert.Equal("", _sanitizer.SanitizeInline(""));
        Assert.Equal("纯文本", _sanitizer.SanitizeInline("纯文本"));
    }

    [Fact]
    public void 块级白名单保留段落图片表格去掉框架表单()
    {
        var html = "<h2>标题</h2><p class=\"lead\">段</p><img src=\"/a.webp\" alt=\"图\" onerror=\"x()\"><iframe src=\"https://evil\"></iframe>"
                 + "<form action=\"/x\"><input name=\"q\"></form><table><tr><td colspan=\"2\">格</td></tr></table><div style=\"color:red\">块</div>";

        var clean = _sanitizer.SanitizeBlock(html);

        Assert.Equal("<h2>标题</h2><p class=\"lead\">段</p><img src=\"/a.webp\" alt=\"图\"><table><tbody><tr><td colspan=\"2\">格</td></tr></tbody></table><div>块</div>", clean);
    }

    [Fact]
    public void 区块树清洗富文本属性原始HTML按能力决定()
    {
        var tree = BlockTree.Parse("""
            {
              "v": 1,
              "blocks": [
                { "id": "p", "type": "core/paragraph", "attrs": { "text": "好<script>x()</script><a href=\"javascript:1\">坏</a>" } },
                { "type": "core/list", "attrs": { "ordered": false, "items": [ "甲<b onclick=\"y()\">乙</b>", "丙" ] } },
                { "type": "core/code", "attrs": { "text": "<script>保留</script>" } },
                { "type": "core/html", "attrs": { "html": "<div class=\"raw\">x</div><script>z()</script>" } },
                { "type": "core/columns", "children": [ { "type": "core/column", "children": [ { "type": "core/quote", "attrs": { "text": "引", "citation": "<i onload=\"w()\">处</i>" } } ] } ] }
              ]
            }
            """);
        var sanitizer = new BlockSanitizer(_sanitizer);

        var filtered = sanitizer.Sanitize(tree, new SanitizeContext(AllowUnfilteredHtml: false));

        Assert.NotSame(tree, filtered);
        Assert.Equal("p", filtered.Blocks[0].Id);
        Assert.Equal("好<a>坏</a>", filtered.Blocks[0].GetString("text"));
        // 旧的 items 字符串数组保存时升级成 core/list-item 子区块（文字照样清洗）
        Assert.False(filtered.Blocks[1].Attrs!.Value.TryGetProperty("items", out _));
        Assert.Equal(["甲<b>乙</b>", "丙"], filtered.Blocks[1].Children.Select(static c => c.GetString("text")));
        Assert.Equal("<script>保留</script>", filtered.Blocks[2].GetString("text"));
        Assert.Equal("<div class=\"raw\">x</div>", filtered.Blocks[3].GetString("html"));
        Assert.Equal("<i>处</i>", filtered.Blocks[4].Children[0].Children[0].GetString("citation"));

        var unfiltered = sanitizer.Sanitize(tree, new SanitizeContext(AllowUnfilteredHtml: true));
        Assert.Equal("<div class=\"raw\">x</div><script>z()</script>", unfiltered.Blocks[3].GetString("html"));
        Assert.Equal("好<a>坏</a>", unfiltered.Blocks[0].GetString("text"));

        // 干净的树原样返回
        Assert.Same(filtered, sanitizer.Sanitize(filtered, new SanitizeContext(AllowUnfilteredHtml: false)));
        Assert.Same(BlockTree.Empty, sanitizer.Sanitize(BlockTree.Empty, new SanitizeContext(AllowUnfilteredHtml: false)));
    }
}

public sealed class FieldStoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 保存活动校验归一化并写索引行修改时替换删除时级联()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();

        var result = await store.SaveAsync(new ContentDraft("event")
        {
            Title = "发布会",
            Fields = FieldTypeTests.Fields(
                ("starts_at", "\"2026-11-01T19:00:00+08:00\""),
                ("on_date", "\"2026-11-01\""),
                ("venue", "\"二楼报告厅\""),
                ("capacity", "\"120\""),
                ("price", "99.5"),
                ("kind", "\"talk\""),
                ("tags", "[\"a\", \"c\"]"),
                ("speakers", "[{ \"type\": \"post\", \"id\": 11 }, { \"type\": \"post\", \"id\": 12 }]"),
                ("poster", "5"),
                ("contact", "\"Host@Example.com\""),
                ("site", "\"https://example.com/\""),
                ("color", "\"#FF0000\""),
                ("notes", "\"<p>备注</p><script>x()</script>\"")),
        }, Ct);

        Assert.False(result.Vetoed, string.Join("；", result.Messages));
        var content = result.Content!;
        Assert.Equal("2026-11-01T19:00:00.0000000+08:00", content.Fields["starts_at"].GetString());
        Assert.Equal(120, content.Fields["capacity"].GetInt32());
        Assert.False(content.Fields["featured"].GetBoolean());
        Assert.Equal("#ff0000", content.Fields["color"].GetString());
        Assert.Equal("<p>备注</p>", content.Fields["notes"].GetString());
        Assert.Equal(content, await store.GetAsync(content.Id, Ct));

        var rows = await db.ContentFieldIndex.AsNoTracking().Where(i => i.ContentId == content.Id).OrderBy(static i => i.Id).ToListAsync(Ct);
        Assert.Equal(["starts_at", "on_date", "venue", "capacity", "price", "featured", "kind", "tags", "tags", "speakers", "speakers", "poster", "contact"], rows.Select(static r => r.Field));
        Assert.All(rows, static r => Assert.Equal("event", r.Type));
        Assert.Equal(new DateTime(2026, 11, 1, 11, 0, 0, DateTimeKind.Utc), rows[0].ValueTime);
        Assert.Equal(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), rows[1].ValueTime);
        Assert.Equal("二楼报告厅", rows[2].ValueText);
        Assert.Equal(120m, rows[3].ValueNumber);
        Assert.Equal(99.5m, rows[4].ValueNumber);
        Assert.Equal(0m, rows[5].ValueNumber);
        Assert.Equal("talk", rows[6].ValueText);
        Assert.Equal(["a", "c"], rows.Where(static r => r.Field == "tags").Select(static r => r.ValueText));
        Assert.Equal([11L, 12L], rows.Where(static r => r.Field == "speakers").Select(static r => r.ValueRef));
        Assert.Equal(5, rows[11].ValueRef);
        Assert.Equal("host@example.com", rows[12].ValueText);

        // 修改：索引行整体替换
        var updated = (await store.SaveAsync(content.ToDraft() with
        {
            Fields = FieldTypeTests.Fields(("starts_at", "\"2026-12-01T10:00:00Z\""), ("tags", "[\"b\"]"), ("featured", "true")),
        }, Ct)).Content!;
        var after = await db.ContentFieldIndex.AsNoTracking().Where(i => i.ContentId == updated.Id).OrderBy(static i => i.Id).ToListAsync(Ct);
        Assert.Equal(["starts_at", "featured", "tags"], after.Select(static r => r.Field));
        Assert.Equal(1m, after[1].ValueNumber);
        Assert.Equal(["featured", "starts_at", "tags"], updated.Fields.Keys.Order(StringComparer.Ordinal));

        // 删除：级联删掉索引行
        Assert.True(await store.DeleteAsync(updated.Id, Ct));
        Assert.Equal(0, await db.ContentFieldIndex.AsNoTracking().CountAsync(i => i.ContentId == updated.Id, Ct));
    }

    [Fact]
    public async Task 字段校验不通过按拒绝返回列出全部问题()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();

        var result = await store.SaveAsync(new ContentDraft("event")
        {
            Title = "坏活动",
            Fields = FieldTypeTests.Fields(("venue", "\"这个地点的名字实在是太长太长太长太长太长了\""), ("capacity", "-1"), ("kind", "\"party\""), ("extra", "1")),
        }, Ct);

        Assert.True(result.Vetoed);
        Assert.Null(result.Content);
        Assert.Equal(
            ["内容类型 event 没有声明字段「extra」", "开始时间（starts_at）是必填的", "地点（venue）最多 20 个字符", "名额（capacity）不能小于 0", "形式（kind）的值「party」不在可选项里"],
            result.Messages);
        Assert.Empty(factory.Recorder.Events);
        Assert.Equal(0, (await store.QueryAsync(new ContentQuery { Types = ["event"] }, Ct)).Total);

        // 文章没有字段：给了就拒绝
        var post = await store.SaveAsync(new ContentDraft("post") { Title = "x", Fields = FieldTypeTests.Fields(("nope", "1")) }, Ct);
        Assert.Equal(["内容类型 post 没有声明字段「nope」"], post.Messages);
    }

    [Fact]
    public async Task 按字段过滤与排序走索引表()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();

        async Task<long> Create(string title, string startsAt, string venue, int capacity, string price, string kind, string tags, bool featured, long speaker)
        {
            var result = await store.SaveAsync(new ContentDraft("event")
            {
                Title = title,
                Status = ContentStatus.Published,
                Fields = FieldTypeTests.Fields(
                    ("starts_at", $"\"{startsAt}\""), ("venue", $"\"{venue}\""), ("capacity", $"{capacity}"), ("price", price), ("kind", $"\"{kind}\""),
                    ("tags", tags), ("featured", featured ? "true" : "false"), ("speakers", $"[{{ \"type\": \"post\", \"id\": {speaker} }}]")),
            }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return result.Content!.Id;
        }

        var small = await Create("小", "2026-11-01T19:00:00+08:00", "一楼小会议室", 50, "0", "talk", "[\"a\"]", false, 1);
        var medium = await Create("中", "2026-11-15T09:00:00Z", "二楼报告厅", 150, "99.5", "workshop", "[\"a\", \"b\"]", true, 2);
        var large = await Create("大", "2026-12-01T09:00:00Z", "大礼堂", 300, "10", "talk", "[]", false, 1);
        var query = new ContentQuery { Types = ["event"] };

        async Task<List<long>> Ids(ContentQuery q) => [.. (await store.QueryAsync(q, Ct)).Items.Select(static c => c.Id)];

        Assert.Equal([large, medium], await Ids(query.WhereField("capacity", FieldOp.Greater, 100).OrderByFieldValue("capacity", descending: true)));
        Assert.Equal([small, medium], await Ids(query.WhereField("capacity", FieldOp.LessOrEqual, 150).OrderByFieldValue("capacity")));
        Assert.Equal([medium], await Ids(query.WhereField("venue", FieldOp.Contains, "报告")));
        Assert.Equal([small], await Ids(query.WhereField("venue", FieldOp.StartsWith, "一").WhereField("capacity", FieldOp.Less, 100)));
        Assert.Empty(await Ids(query.WhereField("venue", FieldOp.StartsWith, "一").WhereField("capacity", FieldOp.Greater, 100)));
        Assert.Equal([medium, large], await Ids(query.WhereField("starts_at", FieldOp.GreaterOrEqual, new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero)).OrderByFieldValue("starts_at")));
        Assert.Equal([small], await Ids(query.WhereField("starts_at", FieldOp.Less, "2026-11-01T12:00:00Z")));
        Assert.Equal([medium], await Ids(query.WhereField("kind", FieldOp.Equal, "workshop")));
        Assert.Equal([large, small], await Ids(query.WhereField("kind", FieldOp.NotEqual, "workshop").OrderByFieldValue("price", descending: true)));
        Assert.Equal([medium], await Ids(query.WhereField("tags", FieldOp.Equal, "b")));
        Assert.Equal([small, medium], await Ids(query.WhereField("tags", FieldOp.Equal, "a").OrderByFieldValue("capacity")));
        Assert.Equal([large], await Ids(query.WhereField("tags", FieldOp.NotEqual, "a")));
        Assert.Equal([medium], await Ids(query.WhereField("featured", FieldOp.Equal, true)));
        Assert.Equal([small, large], await Ids(query.WhereField("speakers", FieldOp.Equal, 1).OrderByFieldValue("capacity")));
        Assert.Equal([medium, large, small], await Ids(query.OrderByFieldValue("price", descending: true)));
        Assert.Equal([small, large, medium], await Ids(query.OrderByFieldValue("price")));
        Assert.Equal(2, (await store.QueryAsync(query.WhereField("kind", FieldOp.Equal, "talk").Paged(1, 1), Ct)).Total);

        // 没指定类型、字段不可索引、字段不属于该类型：都拒绝
        var noType = await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(new ContentQuery().WhereField("capacity", FieldOp.Equal, 1), Ct));
        Assert.Contains("必须先指定内容类型", noType.Message, StringComparison.Ordinal);
        var notIndexed = await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(query.WhereField("site", FieldOp.Equal, "x"), Ct));
        Assert.Contains("不可查询", notIndexed.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(new ContentQuery { Types = ["post"] }.WhereField("capacity", FieldOp.Equal, 1), Ct));
        var badValue = await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(query.WhereField("capacity", FieldOp.Equal, "many"), Ct));
        Assert.Contains("不是数字", badValue.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(query.WhereField("speakers", FieldOp.Greater, 1), Ct));
        await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(query.OrderByFieldValue("color"), Ct));
    }

    [Fact]
    public async Task 插件注册的状态可用未注册的拒绝()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        var statuses = site.Shell.Services.GetRequiredService<IContentStatusRegistry>();
        Assert.Equal(["published"], statuses.PublicStatuses);
        Assert.Equal("netpress", statuses.Find(ContentStatus.Draft)!.PluginId);
        var review = statuses.Find("legal-review")!;
        Assert.Equal("法务审核中", review.Label);
        Assert.False(review.IsPublic);
        Assert.NotEqual("netpress", review.PluginId);
        Assert.NotEqual("", review.PluginId);

        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var saved = (await store.SaveAsync(new ContentDraft("post") { Title = "合同", Status = "legal-review" }, Ct)).Content!;
        Assert.Equal("legal-review", saved.Status);
        Assert.False(saved.IsPublished);
        Assert.Equal(["saved:post/合同:new", "status:->legal-review"], factory.Recorder.Events);
        Assert.Equal("/合同", scope.ServiceProvider.GetRequiredService<Routing.IPermalinkRouter>().PermalinkFor(saved) is { } link ? Uri.UnescapeDataString(link) : null);

        var unknown = await Assert.ThrowsAsync<ContentException>(() => store.SaveAsync(new ContentDraft("post") { Title = "x", Status = "bogus" }, Ct));
        Assert.Contains("没有注册", unknown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 正文保存时按白名单清洗原始HTML看能力()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var body = BlockTree.Parse("""
            {
              "v": 1,
              "blocks": [
                { "type": "core/paragraph", "attrs": { "text": "好<script>x()</script><b onclick=\"y()\">粗</b>" } },
                { "type": "core/html", "attrs": { "html": "<div>x</div><script>z()</script>" } }
              ]
            }
            """);

        var filtered = (await store.SaveAsync(new ContentDraft("post") { Title = "a", Body = body }, Ct)).Content!;
        Assert.Equal("好<b>粗</b>", filtered.Body.Blocks[0].GetString("text"));
        Assert.Equal("<div>x</div>", filtered.Body.Blocks[1].GetString("html"));

        var trusted = (await store.SaveAsync(new ContentDraft("post") { Title = "b", Body = body, AllowUnfilteredHtml = true }, Ct)).Content!;
        Assert.Equal("好<b>粗</b>", trusted.Body.Blocks[0].GetString("text"));
        Assert.Equal("<div>x</div><script>z()</script>", trusted.Body.Blocks[1].GetString("html"));
    }
}
