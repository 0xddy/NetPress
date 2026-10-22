using System.Text.Json;
using Fluid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Samples.HelloHooks;
using NetPress.Testing;
using NetPress.Theming;
using NetPress.Theming.Liquid;

namespace NetPress.Contents.Tests;

public sealed class ThemingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void 主题目录解析主题链()
    {
        var directory = new ThemeDirectory(Options.Create(new ThemingOptions { Path = SiteFactory.ThemesPath }));

        var aurora = directory.Find("aurora");
        Assert.NotNull(aurora);
        Assert.Equal("Aurora", aurora.Manifest.Name);
        Assert.Equal(["primary", "footer"], aurora.Manifest.Menus.Keys);
        Assert.Null(directory.Find("missing"));
        Assert.Null(directory.Find("../etc"));
        Assert.Equal(["aurora", "starter"], directory.List().Select(static t => t.Id));
        Assert.Equal(["aurora"], directory.ResolveChain("aurora").Select(static t => t.Id));
        Assert.Empty(directory.ResolveChain("missing"));
    }

    [Fact]
    public void 层叠文件提供者按层命中并缓存快照()
    {
        var directory = new ThemeDirectory(Options.Create(new ThemingOptions { Path = SiteFactory.ThemesPath }));
        var starter = new PhysicalFileProvider(directory.Find("starter")!.Directory);
        var aurora = new PhysicalFileProvider(directory.Find("aurora")!.Directory);
        var core = new EmbeddedTemplateProvider();
        var files = new LayeredFileProvider(cacheLookups: true, [starter, aurora, core]);

        Assert.Equal(0, files.LayerOf("templates/index.liquid"));
        Assert.Equal(1, files.LayerOf("templates/single.liquid"));
        Assert.Equal(2, files.LayerOf("templates/search.liquid"));
        Assert.Equal(-1, files.LayerOf("templates/nope.liquid"));
        Assert.True(files.GetFileInfo("layouts\\base.liquid").Exists);
        Assert.Contains("templates/404.liquid", core.Paths);
        Assert.False(files.GetFileInfo("templates/nope.liquid").Exists);
    }

    [Fact]
    public void 模板候选按请求上下文生成()
    {
        var context = new RequestContext();
        context.SetMain(new RouteValues { Kind = RouteKind.FrontPage, Path = "/", Types = ["post"] }, ContentPage.Empty);
        Assert.Equal(["front-page", "home", "index"], TemplateResolver.Candidates(context));

        context.SetMain(new RouteValues { Kind = RouteKind.Archive, Path = "/events", Types = ["event"] }, ContentPage.Empty);
        Assert.Equal(["archive-event", "archive", "index"], TemplateResolver.Candidates(context));

        context.SetMain(new RouteValues { Kind = RouteKind.Search, Path = "/search", Types = ["post"], Search = "x" }, ContentPage.Empty);
        Assert.Equal(["search", "index"], TemplateResolver.Candidates(context));

        context.SetMain(RouteValues.NotFound("/x"), ContentPage.Empty);
        Assert.Equal(["404", "index"], TemplateResolver.Candidates(context));

        var content = new Content { Id = 1, Uid = Guid.Empty, Type = "post", Status = ContentStatus.Published, Slug = "hello", Title = "Hello", Locale = "zh-CN", CreatedAt = DateTimeOffset.UnixEpoch, UpdatedAt = DateTimeOffset.UnixEpoch, Version = 0, Template = "full-width" };
        context.SetMain(new RouteValues { Kind = RouteKind.Singular, Path = "/hello", Types = ["post"], Slug = "hello" }, new ContentPage([content], 1, 1, 1));
        Assert.Equal(["full-width", "single-post-hello", "single-post", "single", "index"], TemplateResolver.Candidates(context));
    }

    [Fact]
    public void 令牌编译成CSS自定义属性子主题覆盖父主题()
    {
        using var parent = JsonDocument.Parse("""{ "color": { "palette": [ { "slug": "primary", "value": "#111" }, { "slug": "text", "value": "#222" } ] }, "layout": { "contentSize": "720px" }, "spacing": { "scale": [ "4px", "8px" ] } }""");
        using var child = JsonDocument.Parse("""{ "color": { "palette": [ { "slug": "primary", "value": "#f00;}</style><script>" } ] }, "typography": { "fontSizes": [ { "slug": "xl", "value": "2rem" } ] } }""");

        var css = TokenCss.Compile([parent.RootElement.Clone(), child.RootElement.Clone()]);

        // 分层合并保持 settings 的结构顺序（color → typography → layout → spacing），子主题新加的槽位落在它所属的分组里
        Assert.Equal(":root{--np-color-primary:#f00/stylescript;--np-color-text:#222;--np-font-size-xl:2rem;--np-layout-content:720px;--np-spacing-1:4px;--np-spacing-2:8px;}", css);
        Assert.Null(TokenCss.Compile([null]));
    }

    [Fact]
    public async Task 单页由默认主题的模板渲染并经过标题过滤器()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(HelloHooksPlugin)], cancellationToken: Ct);
        await SeedAsync(site, "测试站");

        var response = await site.SendAsync("/hello-world", Ct);

        Assert.Equal(200, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<!doctype html>", html, StringComparison.Ordinal);
        Assert.Contains("<html lang=\"zh-CN\">", html, StringComparison.Ordinal);
        Assert.Contains("<title>Hello World ✦ · 测试站</title>", html, StringComparison.Ordinal);
        Assert.Contains("<link rel=\"canonical\" href=\"https://example.test/hello-world\">", html, StringComparison.Ordinal);
        Assert.Contains("<style id=\"np-tokens\" nonce=\"", html, StringComparison.Ordinal);
        Assert.Contains(":root{--np-color-primary:#2f5fd0;", html, StringComparison.Ordinal);
        // 主题的 assets/main.css 走资源注册表（句柄 = 主题 ID，每页排队）
        Assert.Contains("<link rel=\"stylesheet\" id=\"aurora-css\" href=\"/_themes/aurora/0.1.0/main.css\">", html, StringComparison.Ordinal);
        Assert.Contains("<body class=\"singular singular-post\">", html, StringComparison.Ordinal);
        Assert.Contains("<article class=\"entry\">", html, StringComparison.Ordinal);
        Assert.Contains("<h1>Hello World ✦</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<p>你好，世界 &lt;b&gt;</p>", html, StringComparison.Ordinal);
        Assert.Contains("<p class=\"site-title\"><a href=\"/\">测试站</a></p>", html, StringComparison.Ordinal);
        Assert.Contains("<nav class=\"np-menu np-menu-primary\" aria-label=\"主导航\" data-menu=\"primary\"></nav>", html, StringComparison.Ordinal);
        Assert.Contains("2026年1月1日", html, StringComparison.Ordinal);
        Assert.Contains("<aside class=\"author-box\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 首页搜索404与分页用对应模板()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await SeedAsync(site, "测试站");
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            for (var i = 1; i <= 11; i++)
            {
                _ = await store.SaveAsync(new ContentDraft("post") { Title = $"P{i}", Status = ContentStatus.Published }, Ct);
            }
        }

        var front = await site.SendAsync("/", Ct);
        Assert.Equal(200, front.StatusCode);
        Assert.Contains("<body class=\"home\">", front.Body, StringComparison.Ordinal);
        Assert.Contains("<article class=\"card\">", front.Body, StringComparison.Ordinal);
        Assert.Contains("rel=\"next\" href=\"/page/2\"", front.Body, StringComparison.Ordinal);
        Assert.Contains("<title>测试站</title>", front.Body, StringComparison.Ordinal);

        var second = await site.SendAsync("/page/2", Ct);
        Assert.Contains("<body class=\"home paged\">", second.Body, StringComparison.Ordinal);
        Assert.Contains("rel=\"prev\" href=\"/\"", second.Body, StringComparison.Ordinal);

        var search = await site.SendAsync("/search?q=Hello", Ct);
        Assert.Equal(200, search.StatusCode);
        Assert.Contains("<title>搜索：Hello · 测试站</title>", search.Body, StringComparison.Ordinal);
        Assert.Contains("/hello-world", search.Body, StringComparison.Ordinal);

        var missing = await site.SendAsync("/no-such-page", Ct);
        Assert.Equal(404, missing.StatusCode);
        Assert.Contains("<section class=\"not-found\">", missing.Body, StringComparison.Ordinal);
        Assert.Contains("<body class=\"error404\">", missing.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 主题缺的模板由核心兜底没有主题时全用核心()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], theme: "starter", cancellationToken: Ct);
        await SeedAsync(site, "测试站");

        var single = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(200, single.StatusCode);
        Assert.Contains("<article class=\"entry entry-post\">", single.Body, StringComparison.Ordinal);
        // starter 主题没有 settings：令牌来自核心默认层，所以任何主题都有完整的 --np-* 集合
        Assert.Contains(":root{--np-color-primary:#2f5fd0;", single.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("/_themes/starter/", single.Body, StringComparison.Ordinal);

        var front = await site.SendAsync("/", Ct);
        Assert.Contains("<header><a href=\"/\">测试站</a>", front.Body, StringComparison.Ordinal);

        var headless = await site.ShellHost.ReloadAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1, Theme = null }, Ct);
        Assert.True(headless.Succeeded, headless.Error?.Message);
        var core = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(200, core.StatusCode);
        Assert.Contains("<footer class=\"site-footer\"><p class=\"colophon\">测试站</p></footer>", core.Body, StringComparison.Ordinal);

        var unknownTheme = await site.ShellHost.ReloadAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1, Theme = "nope" }, Ct);
        Assert.True(unknownTheme.Succeeded);
        Assert.Equal(200, (await site.SendAsync("/hello-world", Ct)).StatusCode);
    }

    [Fact]
    public async Task 渲染钩子与模板候选钩子()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RenderHooksPlugin)], cancellationToken: Ct);
        await SeedAsync(site, "测试站");

        var html = (await site.SendAsync("/hello-world", Ct)).Body;

        Assert.Contains("<meta name=\"x-test\" content=\"head\">", html, StringComparison.Ordinal);
        Assert.Contains("<!-- footer -->", html, StringComparison.Ordinal);
        Assert.Contains("<title>Hello World | 测试站</title>", html, StringComparison.Ordinal);
        Assert.Contains("<body class=\"singular singular-post season-autumn\">", html, StringComparison.Ordinal);
        Assert.Contains("<section class=\"not-found\">", (await site.SendAsync("/hello-world?as=404", Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 沙箱只放行视图模型与基元()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var runtime = site.Shell.Services.GetRequiredService<ThemeRuntime>();

        Assert.Equal("[][][]", runtime.RenderString("[{{ leak }}][{{ leak.connection_string }}][{{ leak.ConnectionString }}]", c => c.SetValue("leak", new Leaky())));
        Assert.Equal("&lt;b&gt;|<b>", runtime.RenderString("{{ s }}|{{ h }}", c =>
        {
            c.SetValue("s", "<b>");
            c.SetValue("h", new Html("<b>"));
        }));
        Assert.Equal("中文", runtime.RenderString("{{ s }}", c => c.SetValue("s", "中文")));
        Assert.Equal("2026年1月5日 08:03", runtime.RenderString("{{ d | date: '%Y年%-m月%-d日 %H:%M' }}", c => c.SetValue("d", new DateTimeOffset(2026, 1, 5, 0, 3, 0, TimeSpan.Zero))));
        Assert.Equal("第一段 第二…", runtime.RenderString("{{ h | excerpt: 6 }}", c => c.SetValue("h", new Html("<p>第一段</p> <p>第二段</p>"))));
        Assert.Equal("/_themes/aurora/0.1.0/main.css|", runtime.RenderString("{{ 'main.css' | asset_url }}|{{ 'nope.css' | asset_url }}"));
        Assert.Throws<InvalidOperationException>(() => runtime.RenderString("{% for i in (1..100000) %}{% for j in (1..100000) %}x{% endfor %}{% endfor %}"));
    }

    private static async Task SeedAsync(TestSite site, string siteName)
    {
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync(siteName, "https://example.test/", "zh-CN", "Asia/Shanghai", cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        _ = await store.SaveAsync(new ContentDraft("post") { Title = "Hello World", Status = ContentStatus.Published, Body = BlockTree.FromText("你好，世界 <b>"), Excerpt = "第一篇" }, Ct);
    }

    private sealed class Leaky
    {
        public string ConnectionString { get; } = "Host=db;Password=SECRET";

        public override string ToString() => ConnectionString;
    }
}

/// <summary>渲染钩子与模板候选钩子的测试插件。</summary>
public sealed class RenderHooksPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.FilterAsync(RenderHooks.Head, static (html, _, _) => ValueTask.FromResult(new Html(html.Value + "<meta name=\"x-test\" content=\"head\">\n")), id: "head");
        shell.Hooks.FilterAsync(RenderHooks.Footer, static (html, _, _) => ValueTask.FromResult(new Html(html.Value + "<!-- footer -->")), id: "footer");
        shell.Hooks.Filter(RenderHooks.Title, static (title, _) => title.Replace(" · ", " | ", StringComparison.Ordinal), id: "title");
        shell.Hooks.Filter(RenderHooks.BodyClass, static (classes, _) => classes + " season-autumn", id: "season");
        shell.Hooks.Filter(TemplateHooks.Candidates, static (candidates, request) => request.Route.Path == "/hello-world" && candidates.Contains("single") ? ["404", .. candidates] : candidates, id: "candidates");
        shell.Hooks.Filter(RequestHooks.Routing, static (route, http) => http.Request.Query.ContainsKey("as") ? route with { Path = route.Path } : route, id: "noop");
    }
}
