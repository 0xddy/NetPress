using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Assets;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Theming.Assets;
using NuGet.Versioning;

namespace NetPress.Contents.Tests;

/// <summary>登记一组资源，单页时排队样式、模块与一段内联脚本（相当于 <c>wp_enqueue_scripts</c>）。</summary>
public sealed class AssetPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Assets.Style("acme", "/acme.css", dependsOn: ["aurora"]);
        shell.Assets.Script("acme-js", "/acme.js");
        shell.Assets.Module("acme-map", "/map.js");
        shell.Hooks.On(
            AssetHooks.Enqueue,
            static (e, _) =>
            {
                if (e.Request.IsSingular)
                {
                    e.Queue.Enqueue("acme");
                    e.Queue.Enqueue("acme-map");
                    e.Queue.AddInlineScript("window.x=1;");
                }

                return ValueTask.CompletedTask;
            },
            id: "enqueue");
    }
}

/// <summary>
/// 资源排队：注册表校验与地址解析、依赖顺序、头部与页脚标记（纯单元，一个用例走完）；
/// 插件按页面类型排队与模板里的 <c>{% asset %}</c>（同一个站点）；CSP 随机数；主题链。
/// </summary>
public sealed class AssetTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void 注册表校验地址解析依赖顺序与头尾标记()
    {
        // —— 步骤：注册表校验句柄属性与来源，解析三种地址 ——
        // 句柄、依赖、属性名的规则，重复登记报出先登记者，以及 wwwroot / 站内路径 / 外链三种来源的地址与默认版本
        var registry = new AssetRegistry();
        registry.Style("ok", "/ok.css");

        Assert.Throws<ArgumentException>(() => registry.Style("Bad", "/x.css"));
        Assert.Throws<ArgumentException>(() => registry.Style("-bad", "/x.css"));
        Assert.Throws<ArgumentException>(() => registry.Style("dep", "/x.css", dependsOn: ["Bad"]));
        Assert.Throws<ArgumentException>(() => registry.Style("attr", "/x.css", attributes: new Dictionary<string, string>(StringComparer.Ordinal) { ["Data-X"] = "1" }));
        Assert.Equal("资源 ok 已由 netpress 登记", Assert.Throws<InvalidOperationException>(() => registry.Script("ok", "/ok.js")).Message);

        var plugin = (IAssetRegistry)registry.ForPlugin(new PluginContext("acme", SemanticVersion.Parse("1.2.0"), "C:/x", false));
        plugin.Style("local", "wwwroot/a.css");
        plugin.Style("site", "/site.css");
        plugin.Style("pinned", "/pinned.css", version: "7");
        plugin.Script("cdn", "https://cdn.example/x.js");
        Assert.Throws<ArgumentException>(() => plugin.Style("escape", "wwwroot/../x.css"));
        Assert.Throws<ArgumentException>(() => plugin.Style("outside", "other/x.css"));
        Assert.Equal("资源 local 已由 acme 登记", Assert.Throws<InvalidOperationException>(() => registry.Style("local", "/other.css")).Message);

        // 插件目录下的文件：地址带版本段，自己不再带 ?v=
        Assert.Equal("/_plugins/acme/1.2.0/a.css", PageAssets.Href(registry.Find("local")!));
        Assert.Null(registry.Find("local")!.Version);
        Assert.Equal("acme", registry.Find("local")!.PluginId);
        Assert.Equal("netpress", registry.Find("ok")!.PluginId);
        Assert.Equal("/site.css?v=1.2.0", PageAssets.Href(registry.Find("site")!));
        Assert.Equal("/pinned.css?v=7", PageAssets.Href(registry.Find("pinned")!));
        Assert.Equal("https://cdn.example/x.js", PageAssets.Href(registry.Find("cdn")!));
        Assert.Null(registry.Find("escape"));
        Assert.Equal(["ok", "local", "site", "pinned", "cdn"], registry.All.Select(static a => a.Handle));

        registry.Freeze();
        Assert.True(registry.IsFrozen);
        Assert.Throws<InvalidOperationException>(() => registry.Style("late", "/late.css"));

        // —— 步骤：依赖按顺序展开，缺失与成环的不输出 ——
        // Always 的排在显式排队之前、依赖先于依赖者；缺依赖与成环只记警告不输出，未登记的句柄排队被忽略
        var dependencies = new AssetRegistry();
        dependencies.Style("c", "/c.css");
        dependencies.Style("b", "/b.css", dependsOn: ["c"]);
        dependencies.Style("a", "/a.css", dependsOn: ["b"]);
        dependencies.Style("broken", "/broken.css", dependsOn: ["nope"]);
        dependencies.Style("one", "/one.css", dependsOn: ["two"]);
        dependencies.Style("two", "/two.css", dependsOn: ["one"]);
        dependencies.Style("always", "/always.css", always: true);

        var sink = new LogSink();
        using var loggers = LoggerFactory.Create(logging => logging.AddProvider(sink));
        var dependencyQueue = new AssetQueue(dependencies, loggers.CreateLogger<AssetQueue>());
        dependencyQueue.Enqueue("a");
        dependencyQueue.Enqueue("broken");
        dependencyQueue.Enqueue("one");
        dependencyQueue.Enqueue("missing-handle");
        dependencyQueue.Enqueue("a");

        Assert.Equal(["a", "broken", "one"], dependencyQueue.Handles);
        Assert.True(dependencyQueue.IsEnqueued("a"));
        Assert.False(dependencyQueue.IsEnqueued("c"));                // 只是依赖，自己没排队
        Assert.True(dependencyQueue.IsEnqueued("always"));            // Always 的算排队
        Assert.False(dependencyQueue.IsEnqueued("missing-handle"));

        var dependencyPage = new PageAssets(dependencies, dependencyQueue);
        var (ordered, roots) = dependencyPage.Resolve();
        Assert.Equal(["always", "c", "b", "a"], ordered.Select(static a => a.Handle));
        Assert.Equal(["a", "always", "broken", "one"], roots.Order(StringComparer.Ordinal));

        dependencyQueue.Dequeue("always");
        Assert.False(dependencyQueue.IsEnqueued("always"));
        Assert.Equal(["c", "b", "a"], dependencyPage.Resolve().Ordered.Select(static a => a.Handle));

        Assert.Contains(sink.Entries, static e => e.Message == "资源 missing-handle 没有登记，排队被忽略");
        Assert.Contains(sink.Entries, static e => e.Message == "资源 broken 的依赖 nope 没有登记，broken 不输出");
        Assert.Contains(sink.Entries, static e => e.Message == "资源 one 的依赖成环（one → two → one），one 不输出");

        // —— 步骤：头部与页脚按约定的标记输出 ——
        // 样式的 media 与额外属性、内联样式、import map（只作依赖的模块预载）、头部与页脚脚本、</script 转义，内联标签共用一个随机数
        var markup = new AssetRegistry();
        markup.Style("s", "/s.css", media: "print", attributes: new Dictionary<string, string>(StringComparer.Ordinal) { ["crossorigin"] = "", ["integrity"] = "sha256-x" });
        markup.Script("h", "/h.js", inHead: true);
        markup.Script("f", "/f.js");
        markup.Module("dep", "/dep.js");
        markup.Module("main", "/main.js", dependsOn: ["dep"]);

        var markupQueue = new AssetQueue(markup, NullLogger<AssetQueue>.Instance);
        markupQueue.Enqueue("s");
        markupQueue.Enqueue("h");
        markupQueue.Enqueue("f");
        markupQueue.Enqueue("main");
        markupQueue.AddInlineStyle("body{color:red}");
        markupQueue.AddInlineScript("var h=1;", inHead: true);
        markupQueue.AddInlineScript("var f='</script>';");

        var markupPage = new PageAssets(markup, markupQueue);
        var nonce = markupPage.Nonce;
        using var head = new StringWriter(CultureInfo.InvariantCulture);
        using var footer = new StringWriter(CultureInfo.InvariantCulture);
        markupPage.WriteHead(head);
        markupPage.WriteFooter(footer);

        Assert.Equal(
            "<link rel=\"stylesheet\" id=\"s-css\" href=\"/s.css\" media=\"print\" crossorigin integrity=\"sha256-x\">\n"
            + "<style nonce=\"" + nonce + "\">body{color:red}</style>\n"
            + "<script type=\"importmap\" nonce=\"" + nonce + "\">{\"imports\":{\"dep\":\"/dep.js\",\"main\":\"/main.js\"}}</script>\n"
            + "<link rel=\"modulepreload\" href=\"/dep.js\">\n"
            + "<script type=\"module\" id=\"main-js\" src=\"/main.js\" nonce=\"" + nonce + "\"></script>\n"
            + "<script id=\"h-js\" src=\"/h.js\"></script>\n"
            + "<script nonce=\"" + nonce + "\">var h=1;</script>\n",
            head.ToString());
        Assert.Equal(
            "<script id=\"f-js\" src=\"/f.js\"></script>\n"
            + "<script nonce=\"" + nonce + "\">var f='<\\/script>';</script>\n",
            footer.ToString());

        // 随机数在一个队列里稳定，换一个请求就换一个
        Assert.Equal(nonce, markupQueue.Nonce);
        Assert.NotEqual(nonce, new AssetQueue(markup, NullLogger<AssetQueue>.Instance).Nonce);

        // 外链模块不附加本站 CSP nonce，避免凭白放行第三方脚本；已显式声明 nonce 时不重复输出
        var externalRegistry = new AssetRegistry();
        externalRegistry.Module("cdn", "https://cdn.example/app.js");
        externalRegistry.Module("custom", "/custom.js", attributes: new Dictionary<string, string>(StringComparer.Ordinal) { ["nonce"] = "explicit" });
        var externalQueue = new AssetQueue(externalRegistry, NullLogger<AssetQueue>.Instance);
        externalQueue.Enqueue("cdn");
        externalQueue.Enqueue("custom");
        using var externalHead = new StringWriter(CultureInfo.InvariantCulture);
        new PageAssets(externalRegistry, externalQueue).WriteHead(externalHead);
        Assert.Contains("<script type=\"module\" id=\"cdn-js\" src=\"https://cdn.example/app.js\"></script>\n", externalHead.ToString(), StringComparison.Ordinal);
        Assert.Contains("<script type=\"module\" id=\"custom-js\" src=\"/custom.js\" nonce=\"explicit\"></script>\n", externalHead.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 插件按页面类型排队且模板asset标签与随机数同值()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(AssetPlugin)], cancellationToken: Ct);
        await SeedAsync(site);

        // —— 步骤：单页由插件钩子排队 ——
        // 主题样式在插件样式之前（依赖），import map 与模块脚本在头部，内联脚本在页脚
        var single = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(200, single.StatusCode);
        var html = single.Body;
        const string themeLink = "<link rel=\"stylesheet\" id=\"aurora-css\" href=\"/_themes/aurora/0.1.0/main.css\">";
        const string pluginLink = "<link rel=\"stylesheet\" id=\"acme-css\" href=\"/acme.css?v=1.0.0\">";
        Assert.Contains(themeLink, html, StringComparison.Ordinal);
        Assert.Contains(pluginLink, html, StringComparison.Ordinal);
        Assert.True(html.IndexOf(themeLink, StringComparison.Ordinal) < html.IndexOf(pluginLink, StringComparison.Ordinal), "主题样式应在依赖它的插件样式之前");
        Assert.Contains("<script type=\"importmap\" nonce=\"" + NonceOf(html) + "\">{\"imports\":{\"acme-map\":\"/map.js?v=1.0.0\"}}</script>", html, StringComparison.Ordinal);
        Assert.Contains("<script type=\"module\" id=\"acme-map-js\" src=\"/map.js?v=1.0.0\" nonce=\"" + NonceOf(html) + "\"></script>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("acme-js-js", html, StringComparison.Ordinal);          // 登记了但没排队的脚本不输出
        Assert.DoesNotContain("modulepreload", html, StringComparison.Ordinal);       // 排了队的模块不预载

        var inline = "<script nonce=\"" + NonceOf(html) + "\">window.x=1;</script>";
        Assert.Contains(inline, html, StringComparison.Ordinal);
        Assert.True(html.IndexOf("<main id=\"main\"", StringComparison.Ordinal) is var mainAt && mainAt >= 0 && mainAt < html.IndexOf(inline, StringComparison.Ordinal), "内联脚本应在页脚");

        // —— 步骤：首页不走插件的排队钩子，一个都不排 ——
        var home = await site.SendAsync("/", Ct);
        Assert.Contains(themeLink, home.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("acme", home.Body, StringComparison.Ordinal);

        // —— 步骤：模板里的 {% asset %} 排队，{{ csp_nonce }} 与内联标签上的随机数是同一个 ——
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            var saved = await store.SaveAsync("aurora", "templates/index.liquid", "{% layout 'base' %}{% asset 'acme' %}<p data-nonce=\"{{ csp_nonce | raw }}\"></p>", Ct);
            Assert.False(saved.Vetoed);
        }

        var overridden = (await site.SendAsync("/", Ct)).Body;
        Assert.Contains(pluginLink, overridden, StringComparison.Ordinal);
        Assert.Contains("<p data-nonce=\"" + NonceOf(overridden) + "\"></p>", overridden, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 内容安全策略头带本次请求的随机数()
    {
        // 整页命中仍进入主路由与结束钩子；只跳过实际模板渲染。
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Caching:Pages:Enabled"] = "true",
            ["Caching:Pages:Paths:0"] = "/hello-world",
            ["Themes:ContentSecurityPolicy"] = "script-src 'nonce-{nonce}'",
        }).Build();
        await using var postgres = await ContentQueryDatabase.CreateOptionalPostgreSqlAsync("NETPRESS_PAGE_CACHE_POSTGRES", Ct);
        await using var factory = new SiteFactory(postgres?.Provider, postgres?.ConnectionString);
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(RecorderPlugin), typeof(PageCacheProbePlugin)],
            null, null, null, true, Ct, configuration: configuration);
        await SeedAsync(site);
        var users = await TestUsers.CreateAsync(site, Ct);

        var response = await site.SendAsync("/hello-world", Ct);
        Assert.Equal("script-src 'nonce-" + NonceOf(response.Body) + "'", response.Headers["Content-Security-Policy"].ToString());
        var rendered = RenderCount();
        Assert.True(rendered > 0);
        var hit = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(rendered, RenderCount());
        Assert.Equal(response.Body.Replace(NonceOf(response.Body), "NONCE", StringComparison.Ordinal), hit.Body.Replace(NonceOf(hit.Body), "NONCE", StringComparison.Ordinal));
        Assert.NotEqual(NonceOf(response.Body), NonceOf(hit.Body));
        Assert.Equal("script-src 'nonce-" + NonceOf(hit.Body) + "'", hit.Headers["Content-Security-Policy"].ToString());
        Assert.Equal(2, factory.Recorder.Events.Count(static e => e == "completed:200"));
        Assert.Equal(2, factory.Recorder.Events.Count(static e => e == "intercept"));

        // 只有显式启用才做串行整页原始延迟测量，保留每个样本供复查。
        if (Environment.GetEnvironmentVariable("NETPRESS_PAGE_CACHE_BENCHMARK") == "1")
        {
            for (var i = 0; i < 10; i++)
                Assert.Equal(200, (await site.SendAsync("/hello-world", Ct)).StatusCode);
            var samples = new double[100];
            for (var i = 0; i < samples.Length; i++)
            {
                var start = Stopwatch.GetTimestamp();
                var measured = await site.SendAsync("/hello-world", Ct);
                samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Assert.Equal(200, measured.StatusCode);
            }
            Assert.Equal(rendered, RenderCount());
            var p95 = samples.Order().ElementAt(94);
            output.WriteLine("整页缓存100 GET原始毫秒=" + string.Join(',', samples.Select(static n => n.ToString("F3", CultureInfo.InvariantCulture))));
            output.WriteLine($"整页缓存p95={p95:F3}ms；目标<5ms");
            Assert.True(p95 < 5, $"匿名整页缓存命中 p95={p95:F3}ms，目标<5ms。");
        }

        // 查询、登录和任意 Cookie 都必须实际渲染，也不覆盖匿名缓存。
        foreach (var request in new[]
        {
            new TestRequest("/hello-world?probe=1"),
            new TestRequest("/hello-world") { User = users.Admin },
            new TestRequest("/hello-world") { Headers = ApiClient.Headers(("Cookie", "probe=1")) },
            new TestRequest("/hello-world") { Headers = ApiClient.Headers(("Authorization", "Bearer ignored")) },
            new TestRequest("/hello-world") { Headers = ApiClient.Headers(("Cache-Control", "no-cache")) },
            new TestRequest("/hello-world") { Headers = ApiClient.Headers(("X-Probe-No-Cache", "1")) },
        })
        {
            var before = RenderCount();
            Assert.Equal(200, (await site.SendAsync(request, Ct)).StatusCode);
            Assert.Equal(before + 1, RenderCount());
        }
        var beforeHit = RenderCount();
        Assert.Equal(200, (await site.SendAsync("/hello-world", Ct)).StatusCode);
        Assert.Equal(beforeHit, RenderCount());
        await site.Shell.Services.GetRequiredService<Microsoft.AspNetCore.OutputCaching.IOutputCacheStore>().EvictByTagAsync("probe:head", Ct);
        Assert.Equal(200, (await site.SendAsync("/hello-world", Ct)).StatusCode);
        Assert.Equal(beforeHit + 1, RenderCount());

        // 默认开启多域名模式：不同请求 Host 分别渲染并独立命中缓存；关闭后缓存立即失效且回退主域名。
        var alias = new TestRequest("/hello-world") { Headers = ApiClient.Headers(("Host", "alias.example.test")) };
        var aliasPage = await site.SendAsync(alias, Ct);
        Assert.Equal(beforeHit + 2, RenderCount());
        Assert.Contains("http://alias.example.test/hello-world", aliasPage.Body, StringComparison.Ordinal);
        var localPage = await site.SendAsync("/hello-world", Ct);
        Assert.Contains("http://localhost/hello-world", localPage.Body, StringComparison.Ordinal);
        var separateOrigins = RenderCount();
        Assert.Contains("http://alias.example.test/hello-world", (await site.SendAsync(alias, Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(separateOrigins, RenderCount());

        await using (var scope = site.CreateScope())
        {
            var general = scope.ServiceProvider.GetRequiredService<NetPress.Settings.IGeneralSettings>();
            await general.SaveAsync((await general.GetAsync(Ct)) with { UrlFromRequest = false }, Ct);
        }
        var fixedOrigin = await site.SendAsync(alias, Ct);
        Assert.Equal(separateOrigins + 1, RenderCount());
        Assert.DoesNotContain("alias.example.test", fixedOrigin.Body, StringComparison.Ordinal);

        await using (var scope = site.CreateScope())
        {
            var general = scope.ServiceProvider.GetRequiredService<NetPress.Settings.IGeneralSettings>();
            await general.SaveAsync((await general.GetAsync(Ct)) with { UrlFromRequest = true }, Ct);
        }

        // 外部连接直接提交正文且不修改 Version，不通过站内失效钩子。
        await using (var scope = site.CreateScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var body = BlockTree.FromText("外部提交新正文").ToJson();
            Assert.Equal(1, await writer.Contents.Where(row => row.Slug == "hello-world")
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Body, body), Ct));
        }
        var changed = await site.SendAsync("/hello-world", Ct);
        Assert.Contains("外部提交新正文", changed.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("你好，世界", changed.Body, StringComparison.Ordinal);

        // 缓存公开正文后改私密和密码，旧正文不能绕过授权。
        var post = (await site.Content.QueryAsync(ContentQuery.For("post"), Ct)).Items.Single();
        post = (await site.Content.SaveAsync(post.ToDraft() with { Status = ContentStatus.Private }, Ct)).Content!;
        var hidden = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(404, hidden.StatusCode);
        Assert.DoesNotContain("外部提交新正文", hidden.Body, StringComparison.Ordinal);
        post = (await site.Content.SaveAsync(post.ToDraft() with { Status = ContentStatus.Published }, Ct)).Content!;
        Assert.Contains("外部提交新正文", (await site.SendAsync("/hello-world", Ct)).Body, StringComparison.Ordinal);
        post = (await site.Content.SaveAsync(post.ToDraft() with { Password = "secret" }, Ct)).Content!;
        var locked = await site.SendAsync("/hello-world", Ct);
        Assert.Contains("post-password-form", locked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("外部提交新正文", locked.Body, StringComparison.Ordinal);
        post = (await site.Content.SaveAsync(post.ToDraft() with { Password = null }, Ct)).Content!;

        // 重建 Shell 后不会取到旧容器中的整页，随后仍可复用。
        var beforeReload = RenderCount();
        Assert.True((await site.ReloadAsync([typeof(PostsPlugin), typeof(RecorderPlugin), typeof(PageCacheProbePlugin)], Ct)).Succeeded);
        Assert.Contains("外部提交新正文", (await site.SendAsync("/hello-world", Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(beforeReload + 1, RenderCount());
        Assert.Equal(200, (await site.SendAsync("/hello-world", Ct)).StatusCode);
        Assert.Equal(beforeReload + 1, RenderCount());

        // 模板渲染中加个性化响应头，不可把正文作为公共页写入。
        factory.Recorder.Add("personalize");
        await using (var scope = site.CreateScope())
        {
            Assert.False((await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/single.liquid", "{% layout 'base' %}<p>{{ content.title }}</p>", Ct)).Vetoed);
        }
        var personalCount = RenderCount();
        var personal = await site.SendAsync("/hello-world", Ct);
        Assert.True(personal.Headers.ContainsKey("X-Page-Personal"));
        Assert.Equal(200, (await site.SendAsync("/hello-world", Ct)).StatusCode);
        Assert.Equal(personalCount + 2, RenderCount());

        // 防伪表单出 Cookie，后续无 Cookie 的匿名请求必须再次渲染。
        factory.Recorder.Clear();
        await using (var scope = site.CreateScope())
        {
            Assert.False((await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", "templates/single.liquid", "{% layout 'base' %}{% form 'login' %}<button>登录</button>{% endform %}", Ct)).Vetoed);
        }
        var formCount = RenderCount();
        var form = await site.SendAsync("/hello-world", Ct);
        Assert.True(form.Headers.ContainsKey("Set-Cookie"));
        Assert.Equal(200, (await site.SendAsync("/hello-world", Ct)).StatusCode);
        Assert.Equal(formCount + 2, RenderCount());

        int RenderCount() => factory.Recorder.Events.Count(static e => e == "page-render");

        await using var bare = new SiteFactory();
        await using var plain = await bare.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await SeedAsync(plain);
        Assert.False((await plain.SendAsync("/hello-world", Ct)).Headers.ContainsKey("Content-Security-Policy"));
    }

    [Fact]
    public async Task 主题链的约定资源父主题在前()
    {
        // 父主题 p 与子主题 c 各有 assets/main.css，c 还有 assets/main.js：样式父在前（子依赖父），脚本句柄是 {id}-script
        var themes = Path.Combine(Path.GetTempPath(), "netpress-tests", $"assets-themes-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(themes, "p", "assets"));
        Directory.CreateDirectory(Path.Combine(themes, "c", "assets"));
        await File.WriteAllTextAsync(Path.Combine(themes, "p", "theme.json"), """{ "id": "p", "name": "P", "version": "1.0.0" }""", Ct);
        await File.WriteAllTextAsync(Path.Combine(themes, "p", "assets", "main.css"), "body{color:#111}", Ct);
        await File.WriteAllTextAsync(Path.Combine(themes, "c", "theme.json"), """{ "id": "c", "name": "C", "version": "2.0.0", "parent": "p" }""", Ct);
        await File.WriteAllTextAsync(Path.Combine(themes, "c", "assets", "main.css"), "body{color:#222}", Ct);
        await File.WriteAllTextAsync(Path.Combine(themes, "c", "assets", "main.js"), "console.log(1);", Ct);
        try
        {
            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin)], null, "c", themes, Ct);
            await SeedAsync(site);

            var html = (await site.SendAsync("/hello-world", Ct)).Body;
            const string parent = "<link rel=\"stylesheet\" id=\"p-css\" href=\"/_themes/p/1.0.0/main.css\">";
            const string child = "<link rel=\"stylesheet\" id=\"c-css\" href=\"/_themes/c/2.0.0/main.css\">";
            Assert.Contains(parent, html, StringComparison.Ordinal);
            Assert.Contains(child, html, StringComparison.Ordinal);
            Assert.True(html.IndexOf(parent, StringComparison.Ordinal) < html.IndexOf(child, StringComparison.Ordinal), "父主题的样式应在子主题之前");
            Assert.Contains("<script id=\"c-script-js\" src=\"/_themes/c/2.0.0/main.js\"></script>", html, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(themes, recursive: true);
        }
    }

    /// <summary>页面里令牌样式上的随机数（整页内联标签共用它）。</summary>
    private static string NonceOf(string html)
    {
        const string marker = "<style id=\"np-tokens\" nonce=\"";
        var start = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, "页面里没有带随机数的令牌样式");
        start += marker.Length;
        return html[start..html.IndexOf('"', start)];
    }

    private static async Task SeedAsync(TestSite site)
    {
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("资源站", "https://example.test/", "zh-CN", "Asia/Shanghai", cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        _ = await store.SaveAsync(new ContentDraft("post") { Title = "Hello World", Status = ContentStatus.Published, Body = BlockTree.FromText("你好，世界"), Excerpt = "第一篇" }, Ct);
    }
}

/// <summary>记录实际模板头部渲染及逐请求拦截；可模拟渲染期间的个性化响应头。</summary>
public sealed class PageCacheProbePlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.Takeover(RequestHooks.Intercept, static (_, ctx) =>
        {
            var http = ctx.Services.GetRequiredService<IHttpContextAccessor>().HttpContext;
            if (http?.Request.Headers.ContainsKey("X-Probe-No-Cache") == true)
                http.Features.Get<NetPress.Caching.IPageCacheFeature>()?.Exclude();
            ctx.Services.GetRequiredService<Recorder>().Add("intercept");
            return ValueTask.FromResult(NetPress.Hooks.Takeover.Unhandled<IResult>());
        }, id: "cache-intercept");
        shell.Hooks.FilterAsync(RenderHooks.Head, static (html, _, ctx) =>
        {
            var recorder = ctx.Services.GetRequiredService<Recorder>();
            recorder.Add("page-render");
            ctx.Services.GetRequiredService<IHttpContextAccessor>().HttpContext!.Features.Get<NetPress.Caching.IPageCacheFeature>()?.AddTag("probe:head");
            var marker = Guid.NewGuid().ToString("N");
            if (recorder.Events.Contains("personalize", StringComparer.Ordinal))
                ctx.Services.GetRequiredService<IHttpContextAccessor>().HttpContext!.Response.Headers["X-Page-Personal"] = marker;
            return ValueTask.FromResult(new Html(html.Value + "<meta name=\"cache-render\" content=\"" + marker + "\">"));
        }, id: "cache-head");
    }
}
