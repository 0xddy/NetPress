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
        return new PermalinkRouter(registry);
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
    public void 单页类型共用一个模式时都是候选()
    {
        var route = CreateRouter().Match("/about");

        Assert.Null(route.Type);
        Assert.Equal(["post", "page"], route.Types);
    }
}
