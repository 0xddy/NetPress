using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Assets;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Theming;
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
public sealed class AssetTests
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
            + "<script type=\"module\" id=\"main-js\" src=\"/main.js\"></script>\n"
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
        Assert.Contains("<script type=\"module\" id=\"acme-map-js\" src=\"/map.js?v=1.0.0\"></script>", html, StringComparison.Ordinal);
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
        // 配了 Themes:ContentSecurityPolicy 才发头，{nonce} 换成页面里内联标签用的那个值
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin)],
            configure: static kernel => kernel.Services.Configure<ThemingOptions>(static o => o.ContentSecurityPolicy = "script-src 'nonce-{nonce}'"),
            cancellationToken: Ct);
        await SeedAsync(site);

        var response = await site.SendAsync("/hello-world", Ct);
        Assert.Equal("script-src 'nonce-" + NonceOf(response.Body) + "'", response.Headers["Content-Security-Policy"].ToString());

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
