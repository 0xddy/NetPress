using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Rendering;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Theming.Liquid;

namespace NetPress.Contents.Tests;

/// <summary>往页脚区域里加一个小工具；登记一个表单。</summary>
public sealed class RegionWidgetPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.Hooks.Filter(RenderHooks.Region.For("footer-widgets"), static (html, _) => new Html(html.Value + "<span class=\"widget\">插件小工具</span>"), id: "widget");
        shell.Forms.Add("signup", "/api/acme/v1/signup");
    }
}

/// <summary>主题系统：主题模板文件清单、用户覆盖层优先并立即生效（经存储与 API）、区域内容与区域钩子、次级查询 / 样板 / 表单 / 过滤器；子主题覆盖父主题；翻译表按站点区域性合并。</summary>
public sealed class ThemeSystemTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 模板清单用户覆盖层区域与次级查询样板表单过滤器()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ApiPlugin), typeof(RegionWidgetPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await SeedAsync(site);

        // —— 步骤：主题模板文件清单 ——
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            Assert.False((await store.SaveAsync("aurora", "templates/single.liquid", "{% layout 'base' %}<p>覆盖</p>", Ct)).Vetoed);
        }

        var files = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/themes/aurora/files", users.Admin, cancellationToken: Ct))
            .EnumerateArray()
            .ToDictionary(static e => e.GetProperty("path").GetString()!, static e => (e.GetProperty("layer").GetString(), e.GetProperty("overridden").GetBoolean()), StringComparer.Ordinal);
        Assert.Equal(("theme", true), files["templates/single.liquid"]);      // 主题自己的，已被覆盖
        Assert.Equal(("theme", false), files["layouts/base.liquid"]);
        Assert.Equal(("theme", false), files["parts/header.liquid"]);
        Assert.Equal(("core", false), files["templates/search.liquid"]);      // aurora 没有，来自核心兜底
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, "/api/v1/admin/themes/nope/files", users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/admin/themes/aurora/files", users.Subscriber, cancellationToken: Ct)).StatusCode);

        // 删掉这条覆盖，下面从主题自己的模板开始
        await using (var scope = site.CreateScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().DeleteAsync("aurora", "templates/single.liquid", Ct));
        }

        // —— 步骤：用户覆盖层优先并立即生效 ——
        Assert.Contains("<article", (await site.SendAsync("/hello-world", Ct)).Body, StringComparison.Ordinal);

        // 校验：解析错误、不允许的路径、布局缺 head 都拒绝；raw 只是提示
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            Assert.Contains("模板无法解析", (await store.SaveAsync("aurora", "templates/single.liquid", "{% if %}", Ct)).Messages[0], StringComparison.Ordinal);
            Assert.Contains("路径只能是", (await store.SaveAsync("aurora", "../x.liquid", "x", Ct)).Messages[0], StringComparison.Ordinal);
            Assert.True((await store.SaveAsync("aurora", "assets/x.liquid", "x", Ct)).Vetoed);
            var layout = await store.SaveAsync("aurora", "layouts/base.liquid", "<html>{% renderbody %}</html>", Ct);
            Assert.Equal(["布局必须有 {% head %}", "布局必须有 {% footer %}"], layout.Messages);
            var saved = await store.SaveAsync("aurora", "templates/single.liquid", "{% layout 'base' %}<p class=\"override\">OVERRIDE {{ content.title | raw }}</p>", Ct);
            Assert.False(saved.Vetoed);
            Assert.Single(saved.Warnings);
            Assert.Equal("templates/single.liquid", saved.Override!.Path);
        }

        var overridden = await site.SendAsync("/hello-world", Ct);
        Assert.Contains("OVERRIDE Hello World", overridden.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<article", overridden.Body, StringComparison.Ordinal);
        Assert.Contains("site-header", overridden.Body, StringComparison.Ordinal);   // 布局与片段仍来自主题

        // 覆盖片段：parts/ 也走同一层
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            Assert.False((await store.SaveAsync("aurora", "parts/header.liquid", "<header class=\"site-header custom\">自定义页眉</header>", Ct)).Vetoed);
            Assert.Equal(2, (await store.ListAsync("aurora", Ct)).Count);
        }

        Assert.Contains("自定义页眉", (await site.SendAsync("/hello-world", Ct)).Body, StringComparison.Ordinal);

        // 经 API：读、改、删；订阅者 403
        var list = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/themes/aurora/templates", users.Admin, cancellationToken: Ct));
        Assert.Equal(2, list.GetArrayLength());
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/admin/themes/aurora/templates", users.Subscriber, cancellationToken: Ct)).StatusCode);
        var rejected = await ApiClient.SendAsync(site, "PUT", "/api/v1/admin/themes/aurora/templates/templates/index.liquid", new { content = "{% for %}" }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, rejected.StatusCode);
        var put = await ApiClient.SendAsync(site, "PUT", "/api/v1/admin/themes/aurora/templates/templates/index.liquid", new { content = "{% layout 'base' %}<p class=\"home-override\">首页覆盖</p>" }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, put.StatusCode);
        Assert.Equal("templates/index.liquid", ApiClient.Json(put).GetProperty("path").GetString());
        Assert.Contains("首页覆盖", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "PUT", "/api/v1/admin/themes/nope/templates/templates/index.liquid", new { content = "x" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", "/api/v1/admin/themes/aurora/templates/templates/single.liquid", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "DELETE", "/api/v1/admin/themes/aurora/templates/templates/single.liquid", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Contains("<article", (await site.SendAsync("/hello-world", Ct)).Body, StringComparison.Ordinal);

        // Shell 重建后覆盖仍在（从库里装进新运行时）
        Assert.True((await site.ReloadAsync([typeof(PostsPlugin), typeof(ApiPlugin), typeof(RegionWidgetPlugin)], Ct)).Succeeded);
        var anonymousHome = await site.SendAsync("/", Ct);
        Assert.Contains("首页覆盖", anonymousHome.Body, StringComparison.Ordinal);
        Assert.False(anonymousHome.Headers.ContainsKey("Set-Cookie"));
        Assert.Equal(2, site.Shell.Services.GetRequiredService<ThemeRuntime>().Overrides.Count);

        // —— 步骤：区域内容与区域钩子 ——
        // 空区域：容器在，插件钩子的小工具在
        var empty = (await site.SendAsync("/", Ct)).Body;
        Assert.Contains("<div class=\"np-region np-region-footer-widgets\" data-region=\"footer-widgets\"><span class=\"widget\">插件小工具</span></div>", empty, StringComparison.Ordinal);

        await using (var scope = site.CreateScope())
        {
            var regions = scope.ServiceProvider.GetRequiredService<IRegionStore>();
            var saved = await regions.SaveAsync("aurora", "footer-widgets", BlockTree.FromText("页脚小工具\n第二段 <script>x</script>"), Ct);
            Assert.Equal(2, saved.Body.Blocks.Count);
            Assert.Single(await regions.ListAsync("aurora", Ct));
        }

        var filled = (await site.SendAsync("/", Ct)).Body;
        Assert.Contains("<p>页脚小工具</p>", filled, StringComparison.Ordinal);
        Assert.Contains("<span class=\"widget\">插件小工具</span></div>", filled, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", filled, StringComparison.Ordinal);

        // 经 API：没声明的区域 400；保存后立即生效；删除
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", "/api/v1/admin/themes/aurora/regions/nope", new { text = "x" }, users.Admin, cancellationToken: Ct)).StatusCode);
        var region = await ApiClient.SendAsync(site, "PUT", "/api/v1/admin/themes/aurora/regions/footer-widgets", new { text = "API 小工具" }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, region.StatusCode);
        Assert.Contains("<p>API 小工具</p>", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        Assert.Equal("footer-widgets", ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/themes/aurora/regions/footer-widgets", users.Admin, cancellationToken: Ct)).GetProperty("region").GetString());
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", "/api/v1/admin/themes/aurora/regions/footer-widgets", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.DoesNotContain("API 小工具", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        // —— 步骤：次级查询、样板、表单与过滤器 ——
        long firstId;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            firstId = (await contents.QueryAsync(ContentQuery.For("post"), Ct)).Items[0].Id;
            foreach (var title in new[] { "Beta", "Alpha", "Gamma" })
            {
                _ = await contents.SaveAsync(new ContentDraft("post") { Title = title, Status = ContentStatus.Published }, Ct);
            }

            foreach (var (title, capacity) in new[] { ("小活动", 10), ("大活动", 500), ("中活动", 100) })
            {
                _ = await contents.SaveAsync(new ContentDraft("event") { Title = title, Status = ContentStatus.Published, Fields = FieldTypeTests.Fields(("capacity", capacity.ToString(System.Globalization.CultureInfo.InvariantCulture))) }, Ct);
            }

            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "草稿不出现" }, Ct);
            var store = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            var template = """
                {% layout 'base' %}
                {% query type: 'post', limit: 2, order: 'title' as posts %}[{% for p in posts %}{{ p.title }},{% endfor %}]
                {% query type: 'post', order: 'title', exclude: first as rest %}[{% for p in rest %}{{ p.title }},{% endfor %}]
                {% query type: 'event', where: 'capacity >= 100', order: 'capacity:desc' as big %}[{% for e in big %}{{ e.title }}:{{ e.fields.capacity }},{% endfor %}]
                {% query type: 'event', where: 'capacity < 50 and capacity > 0' as small %}[{% for e in small %}{{ e.title }},{% endfor %}]
                {% blocks 'patterns/hero' %}
                {% form 'login' %}<button>go</button>{% endform %}
                {% form 'signup' %}x{% endform %}
                {% form 'missing' %}x{% endform %}
                [{% csrf %}]
                <span data-token="{{ csrf_token }}">{{ csrf_field }}</span>
                {{ 'Hello World' | slugify }}|{{ '你好世界 hello world' | word_count }}|{{ '你好世界 hello world' | reading_time }}|{{ site.name | json }}|{{ posts.size | json }}
                """;
            Assert.False((await store.SaveAsync("aurora", "templates/index.liquid", template.Replace("exclude: first", $"exclude: {firstId}", StringComparison.Ordinal), Ct)).Vetoed);
        }

        var formPage = await site.SendAsync("/", Ct);
        Assert.Single(formPage.Headers.SetCookie);
        var body = formPage.Body;
        var span = body.Split("<span data-token=\"", StringSplitOptions.None)[1];
        var token = span[..span.IndexOf('"', StringComparison.Ordinal)];
        Assert.NotEmpty(token);
        Assert.Contains($"value=\"{token}\"></span>", span, StringComparison.Ordinal);
        Assert.Contains("[Alpha,Beta,]", body, StringComparison.Ordinal);
        Assert.Contains("[Alpha,Beta,Gamma,]", body, StringComparison.Ordinal);
        Assert.Contains("[大活动:500,中活动:100,]", body, StringComparison.Ordinal);
        Assert.Contains("[小活动,]", body, StringComparison.Ordinal);
        Assert.Contains("欢迎来到 NetPress", body, StringComparison.Ordinal);
        Assert.Contains("<form method=\"post\" action=\"/account/login\" class=\"np-form np-form-login\" data-form=\"login\"><input type=\"hidden\" name=\"__RequestVerificationToken\"", body, StringComparison.Ordinal);
        Assert.Contains("<button>go</button></form>", body, StringComparison.Ordinal);
        Assert.Contains("action=\"/api/acme/v1/signup\"", body, StringComparison.Ordinal);
        Assert.Contains("<!-- np-form: missing 未登记 -->", body, StringComparison.Ordinal);
        Assert.Contains("[<input type=\"hidden\" name=\"__RequestVerificationToken\"", body, StringComparison.Ordinal);
        Assert.Contains("hello-world|6|1|&quot;主题站&quot;|2", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 子主题覆盖父主题的模板与片段()
    {
        var themes = Path.Combine(Path.GetTempPath(), "netpress-tests", $"themes-{Guid.NewGuid():N}");
        CopyDirectory(Path.Combine(SiteFactory.ThemesPath, "aurora"), Path.Combine(themes, "aurora"));
        Directory.CreateDirectory(Path.Combine(themes, "child", "templates"));
        Directory.CreateDirectory(Path.Combine(themes, "child", "parts"));
        await File.WriteAllTextAsync(Path.Combine(themes, "child", "theme.json"), """{ "id": "child", "name": "Child", "version": "0.1.0", "parent": "aurora", "regions": { "hero": "首屏" } }""", Ct);
        await File.WriteAllTextAsync(Path.Combine(themes, "child", "templates", "single.liquid"), "{% layout 'base' %}<p class=\"child\">CHILD {{ content.title }}</p>{% region 'hero' %}", Ct);
        await File.WriteAllTextAsync(Path.Combine(themes, "child", "parts", "footer.liquid"), "<footer class=\"child-footer\">子主题页脚 {% region 'footer-widgets' %}</footer>", Ct);
        try
        {
            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin)], null, "child", themes, Ct);
            await SeedAsync(site);
            var runtime = site.Shell.Services.GetRequiredService<ThemeRuntime>();
            Assert.Equal(["child", "aurora"], runtime.Chain.Select(static t => t.Id));
            Assert.True(site.Shell.Services.GetRequiredService<IThemePalette>().SupportsStickyPosition);
            Assert.Equal(["footer-widgets", "hero", "sidebar"], runtime.CreateThemeView().Regions.Keys.Order(StringComparer.Ordinal));

            var single = await site.SendAsync("/hello-world", Ct);
            Assert.Contains("CHILD Hello World", single.Body, StringComparison.Ordinal);
            Assert.Contains("site-header", single.Body, StringComparison.Ordinal);        // 父主题的页眉
            Assert.Contains("child-footer", single.Body, StringComparison.Ordinal);       // 子主题的页脚
            Assert.Contains("np-region-hero", single.Body, StringComparison.Ordinal);     // 子主题声明的区域
            Assert.Contains("<article", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);   // 首页仍是父主题的

            // 子主题的覆盖层按主题 ID 存：给父主题的覆盖对子主题也生效（子主题没覆盖那个文件时）
            await using var scope = site.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            Assert.False((await store.SaveAsync("aurora", "templates/index.liquid", "{% layout 'base' %}<p>父主题覆盖的首页</p>", Ct)).Vetoed);
            Assert.Contains("父主题覆盖的首页", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
            Assert.False((await store.SaveAsync("child", "templates/index.liquid", "{% layout 'base' %}<p>子主题覆盖的首页</p>", Ct)).Vetoed);
            Assert.Contains("子主题覆盖的首页", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(themes, recursive: true);
        }
    }

    [Fact]
    public async Task Aurora示例子主题继承父布局与模板且只覆盖页脚()
    {
        var themes = Path.Combine(Path.GetTempPath(), "netpress-tests", $"themes-{Guid.NewGuid():N}");
        var parent = Path.Combine(SiteFactory.ThemesPath, "aurora");
        var sample = Path.GetFullPath(Path.Combine(SiteFactory.ThemesPath, "..", "samples", "AuroraChild"));
        var parentFiles = Directory.GetFiles(parent, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(parent, path), File.ReadAllBytes, StringComparer.Ordinal);
        try
        {
            CopyDirectory(parent, Path.Combine(themes, "aurora"));
            CopyDirectory(sample, Path.Combine(themes, "aurora-child"));

            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin)], null, "aurora-child", themes, Ct);
            await SeedAsync(site);
            var runtime = site.Shell.Services.GetRequiredService<ThemeRuntime>();
            Assert.Equal(["aurora-child", "aurora"], runtime.Chain.Select(static t => t.Id));

            var home = await site.SendAsync("/", Ct);
            var single = await site.SendAsync("/hello-world", Ct);
            foreach (var response in new[] { home, single })
            {
                Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
                Assert.Contains("<!doctype html>", response.Body, StringComparison.Ordinal);
                Assert.Contains("<main id=\"main\" tabindex=\"-1\">", response.Body, StringComparison.Ordinal);
                Assert.Contains("site-header", response.Body, StringComparison.Ordinal);
                Assert.Contains("<footer class=\"site-footer aurora-child-footer\">", response.Body, StringComparison.Ordinal);
                Assert.Contains("data-region=\"footer-widgets\"", response.Body, StringComparison.Ordinal);
                Assert.Contains("<p class=\"colophon\">主题站", response.Body, StringComparison.Ordinal);
            }

            Assert.Contains("<article class=\"card format-standard\">", home.Body, StringComparison.Ordinal);
            Assert.Contains("href=\"/hello-world\">Hello World</a>", home.Body, StringComparison.Ordinal);
            Assert.Contains("<article class=\"entry format-standard\">", single.Body, StringComparison.Ordinal);
            Assert.Contains("<h1>Hello World</h1>", single.Body, StringComparison.Ordinal);
            Assert.Contains("<p>你好，世界</p>", single.Body, StringComparison.Ordinal);

            // 运行时读取与子片段覆盖不会写回父主题，仓库原件和临时副本均保持完整。
            foreach (var directory in new[] { parent, Path.Combine(themes, "aurora") })
            {
                Assert.Equal(parentFiles.Keys.Order(StringComparer.Ordinal), Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(directory, path)).Order(StringComparer.Ordinal));
                foreach (var (path, bytes) in parentFiles)
                {
                    Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(directory, path), Ct));
                }
            }
        }
        finally
        {
            Directory.Delete(themes, recursive: true);
        }
    }

    [Fact]
    public async Task 翻译表按站点区域性合并()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("English site", "https://example.test/", "en-US", "UTC", cancellationToken: Ct);
        await SeedAsync(site, saveSite: false);
        var runtime = site.Shell.Services.GetRequiredService<ThemeRuntime>();
        Assert.Equal("comments", runtime.Translate("条评论"));
        Assert.Equal("未翻译", runtime.Translate("未翻译"));
        var single = (await site.SendAsync("/hello-world", Ct)).Body;
        Assert.Contains("0 comments", single, StringComparison.Ordinal);
        Assert.Contains("No comments yet.", single, StringComparison.Ordinal);
        Assert.Contains(">Post comment<", single, StringComparison.Ordinal);
        Assert.Contains(">Page not found<", (await site.SendAsync("/nope", Ct)).Body, StringComparison.Ordinal);
    }

    private static async Task SeedAsync(TestSite site, bool saveSite = true)
    {
        if (saveSite)
        {
            await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("主题站", "https://example.test/", "zh-CN", "Asia/Shanghai", cancellationToken: Ct);
        }

        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        _ = await store.SaveAsync(new ContentDraft("post") { Title = "Hello World", Status = ContentStatus.Published, Body = BlockTree.FromText("你好，世界"), Excerpt = "第一篇" }, Ct);
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }
}

public sealed partial class ThemeSnapshotTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex(@"/_themes/_styles/[0-9a-f]{16}\.css", RegexOptions.CultureInvariant)]
    private static partial Regex StylesheetPath();

    [Theory]
    [InlineData("home", "/")]
    [InlineData("single", "/hello-world")]
    [InlineData("page", "/about")]
    [InlineData("category", "/category/tech")]
    [InlineData("search", "/search?q=Hello")]
    [InlineData("not-found", "/nope")]
    [InlineData("login", "/account/login")]
    public async Task 典型页面快照(string name, string path)
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("快照站", "https://snapshot.test/", "zh-CN", "Asia/Shanghai", "主题快照", Ct);
        await using (var scope = site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var tech = (await terms.SaveAsync(new TermDraft("category") { Name = "技术", Slug = "tech" }, Ct)).Term!.Id;
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "Hello World", Status = ContentStatus.Published, Body = BlockTree.FromText("你好，世界。\n第二段。"), Excerpt = "第一篇文章", Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [tech] } }, Ct);
            factory.Fixture.Clock.Advance(TimeSpan.FromDays(1));
            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "第二篇", Status = ContentStatus.Published, Body = BlockTree.FromText("内容二") }, Ct);
            _ = await contents.SaveAsync(new ContentDraft("page") { Title = "关于", Slug = "about", Status = ContentStatus.Published, Body = BlockTree.FromText("关于本站") }, Ct);
        }

        var response = await site.SendAsync(path, Ct);
        var html = response.Body.Replace("\r\n", "\n", StringComparison.Ordinal);
        var stylesheet = StylesheetPath().Match(html);
        Assert.True(stylesheet.Success);
        Assert.Equal(StatusCodes.Status200OK, (await site.SendAsync(stylesheet.Value, Ct)).StatusCode);
        html = html.Replace(stylesheet.Value, "/_themes/_styles/{hash}.css", StringComparison.Ordinal);
        await Verify($"HTTP {response.StatusCode}\n\n{html}", "html").UseDirectory("Snapshots").UseTextForParameters(name);
    }
}
