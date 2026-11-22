using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using NetPress.Data;
using NetPress.Routing;

namespace NetPress.Contents.Tests;

/// <summary>固定链接路由器：缺省结构的路径匹配、链接生成、术语 / 作者归档与搜索词；带固定链接设置时的日期 / 数字 / 文章名结构与分类 / 标签前缀。</summary>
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
        taxonomies.Add(PostFormats.Taxonomy, static t => t.Public("type").For("post"));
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
    public void 固定链接设置的日期数字文章名结构与分类标签前缀()
    {
        // —— 步骤：日期和名称型结构按站点时区展开并能匹配回来 ——
        var dated = CreateRouter(new PermalinkSettings("/%year%/%monthnum%/%day%/%postname%/", null, null));
        // UTC 10-24 20:30 = 上海 10-25 04:30
        var post = Post(42, "hello", new DateTimeOffset(2026, 10, 24, 20, 30, 0, TimeSpan.Zero));

        Assert.Equal("/2026/10/25/hello/", dated.PermalinkFor(post));
        var route = dated.Match("/2026/10/25/hello/");
        Assert.Equal(RouteKind.Singular, route.Kind);
        Assert.Equal("hello", route.Slug);
        Assert.Equal(["post"], route.Types);
        var searchPost = post with { Slug = "search" };
        Assert.Equal("/2026/10/25/search/", dated.PermalinkFor(searchPost));
        var searchPostRoute = dated.Match(dated.PermalinkFor(searchPost)!);
        Assert.Equal((RouteKind.Singular, "search", "post"), (searchPostRoute.Kind, searchPostRoute.Slug, searchPostRoute.Type));
        // 页面不受结构影响，仍是 /{slug}
        Assert.Equal("/about", dated.PermalinkFor("page", "about"));
        Assert.Equal(["page"], dated.Match("/about").Types);
        // 年份不是四位数字就不是这个模式
        Assert.Equal(RouteKind.NotFound, dated.Match("/26/10/25/hello").Kind);

        // —— 步骤：数字型按 ID 找，朴素用问号 p ——
        var numeric = CreateRouter(new PermalinkSettings("/archives/%post_id%", null, null));
        Assert.Equal("/archives/42", numeric.PermalinkFor(Post(42, "hello", DateTimeOffset.UnixEpoch)));
        var byId = numeric.Match("/archives/42");
        Assert.Equal(RouteKind.Singular, byId.Kind);
        Assert.Equal(42, byId.ContentId);
        Assert.Null(byId.Slug);
        Assert.Equal([42L], ContentQuery.FromRoute(byId).Ids);

        var plain = CreateRouter(new PermalinkSettings("", null, null));
        Assert.Equal("/?post_format=quote&paged=2", plain.TermArchiveFor(PostFormats.Taxonomy, "post-format-quote", 2));
        var formatRoute = plain.Match("/", new QueryCollection(new Dictionary<string, StringValues> { ["post_format"] = "quote", ["paged"] = "2" }));
        Assert.Equal((RouteKind.TermArchive, PostFormats.Taxonomy, "post-format-quote", 2), (formatRoute.Kind, formatRoute.Taxonomy, formatRoute.Term, formatRoute.Page));
        Assert.Equal("/?p=42", plain.PermalinkFor(Post(42, "hello", DateTimeOffset.UnixEpoch)));
        var query = new QueryCollection(new Dictionary<string, StringValues> { ["p"] = "42" });
        var plainRoute = plain.Match("/", query);
        Assert.Equal(RouteKind.Singular, plainRoute.Kind);
        Assert.Equal(42, plainRoute.ContentId);
        Assert.Equal(RouteKind.FrontPage, plain.Match("/").Kind);

        // —— 步骤：文章名结构与页面共用一个模式 ——
        var named = CreateRouter(new PermalinkSettings("/%postname%/", null, null));
        Assert.Equal("/hello/", named.PermalinkFor(Post(1, "hello", DateTimeOffset.UnixEpoch)));
        Assert.Equal(["post", "page"], named.Match("/hello").Types);
        Assert.Equal(["post", "page"], named.Match("/hello/").Types);

        foreach (var configured in new[] { dated, numeric, plain, named,
            CreateRouter(new PermalinkSettings("/%category%/%postname%/", null, null)),
            CreateRouter(new PermalinkSettings("/%author%/%postname%/", null, null)) })
        {
            Assert.False(configured.CanLinkBySlug("post"));
            Assert.True(configured.CanLinkBySlug("page"));
            Assert.True(configured.CanLinkBySlug("event"));
            Assert.False(configured.CanLinkBySlug("note"));
            Assert.False(configured.CanLinkBySlug("missing"));
        }

        // —— 步骤：分类与标签前缀可以改 ——
        var prefixed = CreateRouter(new PermalinkSettings(null, "/topics", "/blog/keywords"));
        Assert.Equal("/topics/tech", prefixed.TermArchiveFor("category", "tech"));
        Assert.Equal("/blog/keywords/dotnet/page/2", prefixed.TermArchiveFor("tag", "dotnet", 2));
        var category = prefixed.Match("/topics/tech");
        Assert.Equal(RouteKind.TermArchive, category.Kind);
        Assert.Equal("category", category.Taxonomy);
        var tag = prefixed.Match("/blog/keywords/dotnet/page/2");
        Assert.Equal(RouteKind.TermArchive, tag.Kind);
        Assert.Equal("tag", tag.Taxonomy);
        Assert.Equal(2, tag.Page);
        // 原来的前缀不再是术语归档
        Assert.NotEqual(RouteKind.TermArchive, prefixed.Match("/category/tech").Kind);
        // 其它分类法不受影响
        Assert.Equal("/event-category/meetup", prefixed.TermArchiveFor("event-category", "meetup"));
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
    [InlineData("/events/search", RouteKind.Singular, "event", "search", 1)]
    [InlineData("/category/tech", RouteKind.TermArchive, "post", null, 1)]
    [InlineData("/category/tech/page/2", RouteKind.TermArchive, "post", null, 2)]
    [InlineData("/event-category/meetup", RouteKind.TermArchive, "event", null, 1)]
    [InlineData("/category", RouteKind.Singular, "post,page", "category", 1)]
    [InlineData("/internal-tag/x", RouteKind.NotFound, "", null, 1)]
    [InlineData("/author/zhang", RouteKind.AuthorArchive, "post", null, 1)]
    [InlineData("/author/zhang/page/2", RouteKind.AuthorArchive, "post", null, 2)]
    [InlineData("/author", RouteKind.Singular, "post,page", "author", 1)]
    [InlineData("/中文标题", RouteKind.Singular, "post,page", "中文标题", 1)]
    [InlineData("/search", RouteKind.Search, "post,page,event", null, 1)]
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
    public void 缺省路由的搜索词链接生成术语作者归档与共用模式候选()
    {
        var router = CreateRouter();
        Assert.True(router.CanLinkBySlug("post"));
        Assert.True(router.CanLinkBySlug("page"));
        Assert.True(router.CanLinkBySlug("event"));
        Assert.False(router.CanLinkBySlug("note"));
        Assert.False(router.CanLinkBySlug("missing"));

        // —— 步骤：搜索词来自查询串 ——
        var query = new QueryCollection(new Dictionary<string, StringValues> { ["q"] = " 钩子 " });
        var search = router.Match("/search", query);
        Assert.Equal(RouteKind.Search, search.Kind);
        Assert.Equal("钩子", search.Search);
        Assert.Null(router.Match("/search").Search);
        Assert.Equal(["post", "page", "event"], search.Types);
        var selected = router.Match("/search", new QueryCollection(new Dictionary<string, StringValues> { ["q"] = " 钩子 ", ["post_type"] = "page" }));
        Assert.Equal(["page"], selected.Types);
        Assert.Equal("/search/page/2?q=%E9%92%A9%E5%AD%90&post_type=page", router.PageFor(selected, 2));
        Assert.Equal(["page"], router.Match("/search/page/2", new QueryCollection(new Dictionary<string, StringValues> { ["q"] = "钩子", ["post_type"] = "page" })).Types);
        Assert.Equal(["post", "page", "event"], router.Match("/search", new QueryCollection(new Dictionary<string, StringValues> { ["post_type"] = "any" })).Types);
        foreach (var invalid in new[] { "note", "missing", "post,page" })
            Assert.Equal(RouteKind.NotFound, router.Match("/search", new QueryCollection(new Dictionary<string, StringValues> { ["post_type"] = invalid })).Kind);
        var legacy = router.Match("/", new QueryCollection(new Dictionary<string, StringValues>
        {
            ["s"] = " 钩子 ",
            ["paged"] = "2",
            ["post_type"] = "page",
        }));
        Assert.Equal(RouteKind.Search, legacy.Kind);
        Assert.Equal(selected.Search, legacy.Search);
        Assert.Equal(selected.Types, legacy.Types);
        Assert.Equal(2, legacy.Page);
        var empty = router.Match("/", new QueryCollection(new Dictionary<string, StringValues> { ["s"] = "" }));
        Assert.Equal(RouteKind.Search, empty.Kind);
        Assert.Null(empty.Search);
        Assert.Equal(3, router.Match("/search", new QueryCollection(new Dictionary<string, StringValues> { ["q"] = "钩子", ["paged"] = "3" })).Page);

        // —— 步骤：生成固定链接与归档链接 ——
        Assert.Equal("/hello-world", router.PermalinkFor("post", "hello-world"));
        Assert.Equal("/events/%E4%B8%AD%E6%96%87", router.PermalinkFor("event", "中文"));
        Assert.Null(router.PermalinkFor("note", "x"));
        Assert.Null(router.PermalinkFor("missing", "x"));
        Assert.Equal("/events", router.ArchiveFor("event"));
        Assert.Equal("/events/page/2", router.ArchiveFor("event", 2));
        Assert.Null(router.ArchiveFor("post"));
        Assert.Equal("/", router.FrontPage());
        Assert.Equal("/page/4", router.FrontPage(4));

        // —— 步骤：术语归档路由与链接 ——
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

        // —— 步骤：单页类型共用一个模式时都是候选 ——
        var about = router.Match("/about");
        Assert.Null(about.Type);
        Assert.Equal(["post", "page"], about.Types);
    }
}
