using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Samples.HelloHooks;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

public sealed class FrontControllerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 单页首页搜索与404经占位渲染输出()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(HelloHooksPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        await SeedAsync(site);

        var single = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(200, single.StatusCode);
        Assert.StartsWith("text/html", single.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains("<title>Hello World ✦ · NetPress</title>", single.Body, StringComparison.Ordinal);
        Assert.Contains("<h1>Hello World ✦</h1>", single.Body, StringComparison.Ordinal);
        Assert.Contains("<p>你好，世界</p>", single.Body, StringComparison.Ordinal);
        Assert.Contains("resolved:Singular:ok", factory.Recorder.Events);
        Assert.Contains("completed:200", factory.Recorder.Events);

        var front = await site.SendAsync("/", Ct);
        Assert.Equal(200, front.StatusCode);
        Assert.Contains("<a href=\"/hello-world\">Hello World ✦</a>", front.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("草稿", front.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("关于", front.Body, StringComparison.Ordinal);

        var page = await site.SendAsync("/about", Ct);
        Assert.Equal(200, page.StatusCode);
        Assert.Contains("<h1>关于 ✦</h1>", page.Body, StringComparison.Ordinal);

        var search = await site.SendAsync("/search?q=Hello", Ct);
        Assert.Equal(200, search.StatusCode);
        Assert.Contains("/hello-world", search.Body, StringComparison.Ordinal);

        Assert.Equal(404, (await site.SendAsync("/nope", Ct)).StatusCode);       // 匹配 /{slug} 但没有内容：单页 404
        Assert.Equal(404, (await site.SendAsync("/a/b/c", Ct)).StatusCode);      // 没有路由匹配
        Assert.Equal(404, (await site.SendAsync("/draft-post", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/page/9", Ct)).StatusCode);
        Assert.Contains("resolved:NotFound:404", factory.Recorder.Events);
        Assert.Contains("resolved:Singular:404", factory.Recorder.Events);
        Assert.Contains("completed:404", factory.Recorder.Events);
    }

    [Fact]
    public async Task 停用插件后标题恢复原样不重启进程()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(HelloHooksPlugin)], cancellationToken: Ct);
        await SeedAsync(site);
        Assert.Contains("<h1>Hello World ✦</h1>", (await site.SendAsync("/hello-world", Ct)).Body, StringComparison.Ordinal);

        var result = await site.ReloadAsync([typeof(PostsPlugin)], Ct);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Contains("<h1>Hello World</h1>", (await site.SendAsync("/hello-world", Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 拦截与路由过滤器()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(InterceptPlugin)], cancellationToken: Ct);
        await SeedAsync(site);

        var redirect = await site.SendAsync("/go", Ct);
        Assert.Equal(302, redirect.StatusCode);
        Assert.Equal("/hello-world", redirect.Headers.Location.ToString());

        var alias = await site.SendAsync("/alias", Ct);
        Assert.Equal(200, alias.StatusCode);
        Assert.Contains("<body class=\"home\">", alias.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 分页链接()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            for (var i = 1; i <= 12; i++)
            {
                _ = await store.SaveAsync(new ContentDraft("post") { Title = $"P{i}", Status = ContentStatus.Published }, Ct);
            }
        }

        var first = await site.SendAsync("/", Ct);
        Assert.Contains("rel=\"next\" href=\"/page/2\"", first.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("rel=\"prev\"", first.Body, StringComparison.Ordinal);
        var second = await site.SendAsync("/page/2", Ct);
        Assert.Equal(200, second.StatusCode);
        Assert.Contains("rel=\"prev\" href=\"/\"", second.Body, StringComparison.Ordinal);
        Assert.Contains("第 2 / 2 页", second.Body, StringComparison.Ordinal);
    }

    private static async Task SeedAsync(TestSite site)
    {
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        _ = await store.SaveAsync(new ContentDraft("post") { Title = "Hello World", Status = ContentStatus.Published, Body = BlockTree.FromText("你好，世界") }, Ct);
        _ = await store.SaveAsync(new ContentDraft("post") { Title = "Draft Post", Status = ContentStatus.Draft }, Ct);
        _ = await store.SaveAsync(new ContentDraft("page") { Title = "关于", Slug = "about", Status = ContentStatus.Published }, Ct);
    }
}
