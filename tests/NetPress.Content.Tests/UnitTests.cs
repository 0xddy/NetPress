using AngleSharp.Html.Parser;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Blocks;
using NetPress.Routing;
using NuGet.Versioning;

namespace NetPress.Contents.Tests;

public sealed class DefaultSlugGeneratorTests
{
    [Theory]
    [InlineData("Hello World!", "hello-world")]
    [InlineData("  NetPress 技术方案：从 WordPress 拆解 ", "netpress-技术方案-从-wordpress-拆解")]
    [InlineData("Café au lait", "cafe-au-lait")]
    [InlineData("a--b__c", "a-b-c")]
    [InlineData("!!!", "")]
    [InlineData("2026/10/22 日报", "2026-10-22-日报")]
    public void 由标题生成slug(string title, string expected)
    {
        Assert.Equal(expected, new DefaultSlugGenerator().Generate(title));
    }

    [Theory]
    [InlineData("hello-world", true)]
    [InlineData("中文", true)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    [InlineData("a/b", false)]
    [InlineData("a?b", false)]
    public void slug合法性(string slug, bool valid)
    {
        Assert.Equal(valid, DefaultSlugGenerator.IsValid(slug));
    }
}

/// <summary>核心区块渲染成 HTML（未知区块不输出）；纯文本正文每行一个段落并编码，往返与空树。</summary>
public sealed class CoreBlockRendererTests
{
    [Fact]
    public void 核心区块渲染成HTML与纯文本正文的段落编码()
    {
        // —— 步骤：核心区块渲染成 HTML，未知区块不输出 ——
        var tree = BlockTree.Parse("""
            {
              "v": 1,
              "blocks": [
                { "id": "h", "type": "core/heading", "attrs": { "level": 2, "text": "标题 <em>强调</em>" } },
                { "type": "core/paragraph", "attrs": { "text": "第一段" } },
                { "type": "core/list", "attrs": { "ordered": true, "items": [ "甲", "乙" ] } },
                { "type": "core/quote", "attrs": { "text": "引文", "citation": "出处 <b>" } },
                { "type": "core/code", "attrs": { "text": "<script>alert(1)</script>" } },
                { "type": "core/image", "attrs": { "url": "/a.webp", "alt": "图 \"a\"", "width": 640, "height": 360, "caption": "说明" } },
                { "type": "core/separator" },
                { "type": "core/html", "attrs": { "html": "<div class=\"raw\">x</div>" } },
                { "type": "core/columns", "children": [ { "type": "core/column", "children": [ { "type": "core/paragraph", "attrs": { "text": "栏" } } ] } ] },
                { "type": "acme/unknown", "attrs": { "text": "不该出现" } }
              ]
            }
            """);

        var html = new CoreBlockRenderer().Render(tree).Value;

        Assert.Contains("<h2>标题 <em>强调</em></h2>", html, StringComparison.Ordinal);
        Assert.Contains("<p>第一段</p>", html, StringComparison.Ordinal);
        Assert.Contains("<ol>\n<li>甲</li>\n<li>乙</li>\n</ol>", html, StringComparison.Ordinal);
        Assert.Contains("<blockquote class=\"np-block-quote\"><p>引文</p><cite>出处 &lt;b&gt;</cite></blockquote>", html, StringComparison.Ordinal);
        Assert.Contains("<pre><code>&lt;script&gt;alert(1)&lt;/script&gt;</code></pre>", html, StringComparison.Ordinal);
        Assert.Contains("<img src=\"/a.webp\" alt=\"图 &quot;a&quot;\" style=\"width:640px;height:360px\" width=\"640\" height=\"360\" loading=\"lazy\" decoding=\"async\">", html, StringComparison.Ordinal);
        Assert.Contains("<hr class=\"np-block-separator\">", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"raw\">x</div>", html, StringComparison.Ordinal);
        using var document = new HtmlParser().ParseDocument(html);
        var columns = Assert.Single(document.QuerySelectorAll("div.np-columns"));
        var column = Assert.Single(columns.Children);
        Assert.Contains("np-column", column.ClassList);
        Assert.Equal("栏", Assert.Single(column.Children).TextContent);
        Assert.DoesNotContain("不该出现", html, StringComparison.Ordinal);
        Assert.Equal(10, tree.Flatten().Count() - 2);

        // —— 步骤：纯文本正文每行一个段落并编码 ——
        var text = BlockTree.FromText("第一行 <b>\n\n第二行");

        Assert.Equal(2, text.Blocks.Count);
        Assert.Equal("core/paragraph", text.Blocks[0].Type);
        Assert.Equal("第一行 &lt;b&gt;", text.Blocks[0].GetString("text"));
        var roundTrip = BlockTree.Parse(text.ToJson());
        Assert.Equal("第二行", roundTrip.Blocks[1].GetString("text"));
        Assert.True(BlockTree.Parse("").IsEmpty);
        Assert.Equal("""{"v":1,"blocks":[]}""", BlockTree.Empty.ToJson());
    }
}

/// <summary>内容类型注册表：条目记到插件名下、重复注册失败、覆盖与修改有记录、冻结后不能再加；特性开关。</summary>
public sealed class ContentTypeRegistryTests
{
    private static readonly PluginContext Acme = new("acme.a", SemanticVersion.Parse("1.0.0"), "", false);
    private static readonly PluginContext Other = new("acme.b", SemanticVersion.Parse("1.0.0"), "", false);

    [Fact]
    public void 条目记到插件名下重复注册失败覆盖修改有记录与特性开关()
    {
        // —— 步骤：条目记到插件名下，重复注册失败，覆盖与修改有记录 ——
        var registry = new ContentTypeRegistry(NullLogger<ContentTypeRegistry>.Instance);
        var a = (IContentTypeRegistry)registry.ForPlugin(Acme);
        var b = (IContentTypeRegistry)registry.ForPlugin(Other);

        a.Add("event", static t => t.Label("活动").Public("/events/{slug}", archive: "events").Taxonomies("event-category"));
        var ex = Assert.Throws<InvalidOperationException>(() => b.Add("event", static t => t.Label("别的")));
        Assert.Contains("acme.a", ex.Message, StringComparison.Ordinal);

        b.Modify("event", static t => t.Supports(ContentFeature.Comments, false).Label("活动（改）"));
        b.Modify("missing", static t => t.Label("x"));
        b.Replace("event", static t => t.Label("活动（覆盖）").Internal());

        var definition = registry.Get("event");
        Assert.Equal("活动（覆盖）", definition.Label);
        Assert.Equal("acme.b", definition.PluginId);
        Assert.False(definition.IsPublic);
        Assert.Single(registry.Overrides, static o => o.Contains("acme.b", StringComparison.Ordinal) && o.Contains("acme.a", StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => a.Add("Bad Name", static _ => { }));
        Assert.Throws<ArgumentException>(() => a.Add("ok", static t => t.Public("no-slug")));

        // —— 步骤：特性开关 ——
        registry.Add("doc", static t => t.Supports(ContentFeature.Title | ContentFeature.Body).Supports(ContentFeature.Comments, true).Supports(ContentFeature.Body, false));

        var doc = registry.Get("doc");

        Assert.True(doc.Has(ContentFeature.Title));
        Assert.True(doc.Has(ContentFeature.Comments));
        Assert.False(doc.Has(ContentFeature.Body));
        Assert.Equal("netpress", doc.PluginId);

        // —— 步骤：冻结后不能再加 ——
        registry.Freeze();
        Assert.True(registry.IsFrozen);
        Assert.Throws<InvalidOperationException>(() => a.Add("late", static _ => { }));
        Assert.Null(registry.Find("late"));
        Assert.Throws<KeyNotFoundException>(() => registry.Get("late"));
    }
}

/// <summary>内容查询：由路由值构造主查询；查询对象不可变，分页与页数。</summary>
public sealed class ContentQueryTests
{
    [Fact]
    public void 由路由值构造主查询且查询不可变()
    {
        // —— 步骤：由路由值构造主查询 ——
        var singular = ContentQuery.FromRoute(new RouteValues { Kind = RouteKind.Singular, Path = "/x", Types = ["post", "page"], Slug = "x" });
        Assert.Equal(["post", "page"], singular.Types);
        Assert.Equal("x", singular.Slug);
        Assert.Equal([ContentStatus.Published], singular.Statuses);
        Assert.Equal(1, singular.PageSize);

        var front = ContentQuery.FromRoute(new RouteValues { Kind = RouteKind.FrontPage, Path = "/", Types = ["post"], Page = 3 });
        Assert.Equal(3, front.Page);
        Assert.Null(front.Slug);

        var search = ContentQuery.FromRoute(new RouteValues { Kind = RouteKind.Search, Path = "/search", Types = ["post"], Search = "钩子" });
        Assert.Equal("钩子", search.Search);

        var notFound = ContentQuery.FromRoute(RouteValues.NotFound("/nope"));
        Assert.Equal([-1L], notFound.Ids);

        // —— 步骤：查询是不可变的 ——
        var query = ContentQuery.For("post", "page").ExcludeTypes("page").Paged(2, 5).WithStatus(ContentStatus.Draft).OrderBy(ContentOrder.TitleAscending);

        Assert.Equal(["post"], query.Types);
        Assert.Equal(2, query.Page);
        Assert.Equal(5, query.PageSize);
        Assert.Equal(ContentOrder.TitleAscending, query.Order);
        Assert.Equal(ContentQuery.MaxPageSize, query.Paged(1, 10_000).PageSize);
        Assert.Throws<ArgumentOutOfRangeException>(() => query.Paged(0));
        var page = new ContentPage([], 2, 10, 25);
        Assert.Equal(3, page.TotalPages);
        Assert.True(page.HasNext);
        Assert.True(page.HasPrevious);
    }
}
