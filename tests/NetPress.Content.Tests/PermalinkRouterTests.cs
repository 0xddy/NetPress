using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using NetPress.Routing;

namespace NetPress.Contents.Tests;

public sealed class PermalinkRouterTests
{
    private static PermalinkRouter CreateRouter()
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
        taxonomies.Freeze();
        return new PermalinkRouter(registry, taxonomies);
    }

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
