using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using NetPress.Data;
using NetPress.Routing;

namespace NetPress.Contents.Tests;

public sealed class PermalinkRouterTests
{
    private static PermalinkRouter CreateRouter() => CreateRouter(null);

    /// <summary>带固定链接设置的路由器（站点时区上海，时间固定在 2026-10-25 08:00 UTC）。</summary>
    private static PermalinkRouter CreateRouter(PermalinkSettings? settings)
    {
        var registry = new ContentTypeRegistry(NullLogger<ContentTypeRegistry>.Instance);
        registry.Add("post", static t => t.Label("文章").Public("/{slug}", showOnFrontPage: true));
        registry.Add("page", static t => t.Label("页面").Public("/{slug}"));
        registry.Add("event", static t => t.Label("活动").Public("/events/{slug}", archive: "events"));
        registry.Add("note", static t => t.Label("内部").Internal());
        registry.Freeze();
        var taxonomies = new Taxonomies.TaxonomyRegistry(NullLogger<Taxonomies.TaxonomyRegistry>.Instance);
        taxonomies.Add("category", static t => t.Label("分类").Hierarchical().Public("category").For("post"));
        taxonomies.Add("event-category", static t => t.Label("活动分类").Public("event-category").For("event", "note"));
        taxonomies.Add("internal-tag", static t => t.Label("内部标签").For("post"));
        taxonomies.Add("tag", static t => t.Label("标签").Public("tag").For("post"));
        taxonomies.Freeze();
        return settings is null
            ? new PermalinkRouter(registry, taxonomies)
            : new PermalinkRouter(registry, taxonomies, PermalinkSettingsProvider.Fixed(settings), new FixedSite(), null, new FixedTime());
    }

    private sealed class FixedSite : NetPress.Sites.ISiteInfo
    {
        public NetPress.Sites.SiteInfo Current { get; } = new("测试", null, "https://example.com", "zh-CN", "Asia/Shanghai");
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 10, 25, 8, 0, 0, TimeSpan.Zero);
    }

    private static Content Post(long id, string slug, DateTimeOffset published) => new()
    {
        Id = id,
        Uid = Guid.CreateVersion7(),
        Type = "post",
        Status = ContentStatus.Published,
        Slug = slug,
        Title = slug,
        Locale = "zh-CN",
        PublishedAt = published,
        CreatedAt = published,
        UpdatedAt = published,
        Version = 1,
    };

    [Fact]
    public void 日期和名称型结构按站点时区展开并能匹配回来()
    {
        var router = CreateRouter(new PermalinkSettings("/%year%/%monthnum%/%day%/%postname%/", null, null));
        // UTC 10-24 20:30 = 上海 10-25 04:30
        var post = Post(42, "hello", new DateTimeOffset(2026, 10, 24, 20, 30, 0, TimeSpan.Zero));

        Assert.Equal("/2026/10/25/hello/", router.PermalinkFor(post));
        var route = router.Match("/2026/10/25/hello/");
        Assert.Equal(RouteKind.Singular, route.Kind);
        Assert.Equal("hello", route.Slug);
        Assert.Equal(["post"], route.Types);
        // 页面不受结构影响，仍是 /{slug}
        Assert.Equal("/about", router.PermalinkFor("page", "about"));
        Assert.Equal(["page"], router.Match("/about").Types);
        // 年份不是四位数字就不是这个模式
        Assert.Equal(RouteKind.NotFound, router.Match("/26/10/25/hello").Kind);
    }

    [Fact]
    public void 数字型按ID找朴素用问号p()
    {
        var numeric = CreateRouter(new PermalinkSettings("/archives/%post_id%", null, null));
        Assert.Equal("/archives/42", numeric.PermalinkFor(Post(42, "hello", DateTimeOffset.UnixEpoch)));
        var byId = numeric.Match("/archives/42");
        Assert.Equal(RouteKind.Singular, byId.Kind);
        Assert.Equal(42, byId.ContentId);
        Assert.Null(byId.Slug);
        Assert.Equal([42L], ContentQuery.FromRoute(byId).Ids);

        var plain = CreateRouter(new PermalinkSettings("", null, null));
        Assert.Equal("/?p=42", plain.PermalinkFor(Post(42, "hello", DateTimeOffset.UnixEpoch)));
        var query = new QueryCollection(new Dictionary<string, StringValues> { ["p"] = "42" });
        var route = plain.Match("/", query);
        Assert.Equal(RouteKind.Singular, route.Kind);
        Assert.Equal(42, route.ContentId);
        Assert.Equal(RouteKind.FrontPage, plain.Match("/").Kind);
    }

    [Fact]
    public void 文章名结构与页面共用一个模式()
    {
        var router = CreateRouter(new PermalinkSettings("/%postname%/", null, null));
        Assert.Equal("/hello/", router.PermalinkFor(Post(1, "hello", DateTimeOffset.UnixEpoch)));
        Assert.Equal(["post", "page"], router.Match("/hello").Types);
        Assert.Equal(["post", "page"], router.Match("/hello/").Types);
    }

    [Fact]
    public void 分类与标签前缀可以改()
    {
        var router = CreateRouter(new PermalinkSettings(null, "/topics", "/blog/keywords"));
        Assert.Equal("/topics/tech", router.TermArchiveFor("category", "tech"));
        Assert.Equal("/blog/keywords/dotnet/page/2", router.TermArchiveFor("tag", "dotnet", 2));
        var category = router.Match("/topics/tech");
        Assert.Equal(RouteKind.TermArchive, category.Kind);
        Assert.Equal("category", category.Taxonomy);
        var tag = router.Match("/blog/keywords/dotnet/page/2");
        Assert.Equal(RouteKind.TermArchive, tag.Kind);
        Assert.Equal("tag", tag.Taxonomy);
        Assert.Equal(2, tag.Page);
        // 原来的前缀不再是术语归档
        Assert.NotEqual(RouteKind.TermArchive, router.Match("/category/tech").Kind);
        // 其它分类法不受影响
        Assert.Equal("/event-category/meetup", router.TermArchiveFor("event-category", "meetup"));
        // 前缀留空 = 缺省
        Assert.Equal("/category/tech", CreateRouter(new PermalinkSettings(null, "", "")).TermArchiveFor("category", "tech"));
    }

    [Theory]
    [InlineData("%postname%", "/%postname%")]
    [InlineData("//%year%//%postname%#/", "/%year%/%postname%/")]
    [InlineData("  ", "")]
    public void 结构照WordPress规范化(string input, string expected) => Assert.Equal(expected, PermalinkSettings.NormalizeStructure(input));

    [Theory]
    [InlineData("topics", "/topics")]
    [InlineData("/topics/", "/topics")]
    [InlineData("", "")]
    public void 前缀照WordPress规范化(string input, string expected) => Assert.Equal(expected, PermalinkSettings.NormalizeBase(input));

    [Theory]
    [InlineData("/", RouteKind.FrontPage, "post", null, 1)]
    [InlineData("", RouteKind.FrontPage, "post", null, 1)]
    [InlineData("/page/3", RouteKind.FrontPage, "post", null, 3)]
    [InlineData("/hello-world", RouteKind.Singular, "post,page", "hello-world", 1)]
    [InlineData("/hello-world/", RouteKind.Singular, "post,page", "hello-world", 1)]
    [InlineData("/hello-world/page/2", RouteKind.Singular, "post,page", "hello-world", 2)]
    [InlineData("/events", RouteKind.Archive, "event", null, 1)]
    [InlineData("/events/page/2", RouteKind.Archive, "event", null, 2)]
    [InlineData("/events/meetup", RouteKind.Singular, "event", "meetup", 1)]
    [InlineData("/category/tech", RouteKind.TermArchive, "post", null, 1)]
    [InlineData("/category/tech/page/2", RouteKind.TermArchive, "post", null, 2)]
    [InlineData("/event-category/meetup", RouteKind.TermArchive, "event", null, 1)]
    [InlineData("/category", RouteKind.Singular, "post,page", "category", 1)]
    [InlineData("/internal-tag/x", RouteKind.NotFound, "", null, 1)]
    [InlineData("/author/zhang", RouteKind.AuthorArchive, "post", null, 1)]
    [InlineData("/author/zhang/page/2", RouteKind.AuthorArchive, "post", null, 2)]
    [InlineData("/author", RouteKind.Singular, "post,page", "author", 1)]
    [InlineData("/中文标题", RouteKind.Singular, "post,page", "中文标题", 1)]
    [InlineData("/search", RouteKind.Search, "post", null, 1)]
    [InlineData("/a/b/c", RouteKind.NotFound, "", null, 1)]
    [InlineData("/events/meetup/extra", RouteKind.NotFound, "", null, 1)]
    [InlineData("/page/0", RouteKind.NotFound, "", null, 1)]
    public void 路径匹配成路由值(string path, RouteKind kind, string types, string? slug, int page)
    {
        var route = CreateRouter().Match(new PathString(path));

        Assert.Equal(kind, route.Kind);
        Assert.Equal(types.Length == 0 ? [] : types.Split(','), route.Types);
        Assert.Equal(slug, route.Slug);
        Assert.Equal(page, route.Page);
    }

    [Fact]
    public void 搜索词来自查询串()
    {
        var query = new QueryCollection(new Dictionary<string, StringValues> { ["q"] = " 钩子 " });

        var route = CreateRouter().Match("/search", query);

        Assert.Equal(RouteKind.Search, route.Kind);
        Assert.Equal("钩子", route.Search);
        Assert.Null(CreateRouter().Match("/search").Search);
    }

    [Fact]
    public void 生成固定链接与归档链接()
    {
        var router = CreateRouter();

        Assert.Equal("/hello-world", router.PermalinkFor("post", "hello-world"));
        Assert.Equal("/events/%E4%B8%AD%E6%96%87", router.PermalinkFor("event", "中文"));
        Assert.Null(router.PermalinkFor("note", "x"));
        Assert.Null(router.PermalinkFor("missing", "x"));
        Assert.Equal("/events", router.ArchiveFor("event"));
        Assert.Equal("/events/page/2", router.ArchiveFor("event", 2));
        Assert.Null(router.ArchiveFor("post"));
        Assert.Equal("/", router.FrontPage());
        Assert.Equal("/page/4", router.FrontPage(4));
    }

    [Fact]
    public void 术语归档路由与链接()
    {
        var router = CreateRouter();

        var route = router.Match("/category/%E6%8A%80%E6%9C%AF/page/3");
        Assert.Equal(RouteKind.TermArchive, route.Kind);
        Assert.Equal("category", route.Taxonomy);
        Assert.Equal("技术", route.Term);   // PathString 按 URI 片段解码
        Assert.Equal(["post"], route.Types);
        Assert.Equal(3, route.Page);
        Assert.Null(route.Slug);

        Assert.Equal("/category/tech", router.TermArchiveFor("category", "tech"));
        Assert.Equal("/category/tech/page/2", router.TermArchiveFor("category", "tech", 2));
        Assert.Equal("/category/%E6%8A%80%E6%9C%AF", router.TermArchiveFor("category", "技术"));
        Assert.Null(router.TermArchiveFor("internal-tag", "x"));
        Assert.Null(router.TermArchiveFor("missing", "x"));

        var author = router.Match("/author/zhang");
        Assert.Equal("zhang", author.Author);
        Assert.Equal(["post"], author.Types);
        Assert.Equal("/author/zhang", router.AuthorArchiveFor("zhang"));
        Assert.Equal("/author/%E5%BC%A0%E4%B8%89/page/2", router.AuthorArchiveFor("张三", 2));
    }

    [Fact]
    public void 单页类型共用一个模式时都是候选()
    {
        var route = CreateRouter().Match("/about");

        Assert.Null(route.Type);
        Assert.Equal(["post", "page"], route.Types);
    }
}
