using System.Globalization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Menus;
using NetPress.Modules.Posts;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Theming;
using NetPress.Theming.Assemblies;
using NetPress.Theming.Preview;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>主题程序集 <c>Configure</c> 的调用顺序记录（父先子后）。</summary>
public static class ThemeConfigureLog
{
    private static readonly List<string> Items = [];

    /// <summary>已记录的条目，按调用顺序。</summary>
    public static IReadOnlyList<string> Entries => Items;

    /// <summary>清空。</summary>
    public static void Clear() => Items.Clear();

    /// <summary>记一条。</summary>
    /// <param name="entry">条目。</param>
    public static void Add(string entry) => Items.Add(entry);
}

/// <summary>父主题的程序集：过滤器、标签、区块样式、样板目录、资源与一个呈现钩子。</summary>
public sealed class ParentTheme : Theme
{
    public override void Configure(IThemeBuilder theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ThemeConfigureLog.Add($"{theme.Theme.Id}:{theme.Theme.ParentId ?? "-"}");
        theme.Liquid.Filter("shout", static (input, _, _) => ValueTask.FromResult<object?>((input as string ?? "").ToUpperInvariant() + "!"));
        theme.Liquid.Tag("greeting", static (arguments, _) =>
            ValueTask.FromResult("<b>hello " + (arguments[0] as string ?? "") + " / " + (arguments.Text("name") ?? "") + "</b>"));
        theme.Blocks.AddStyle("core/separator", "wide", "主题宽线");
        theme.Blocks.AddStyle("core/button", "outline", "描边");
        theme.Blocks.AddStyle("core/button", "fill", "实心");
        theme.Patterns.AddDirectory("extra");
        theme.Assets.Style("p", "assets/main.css", always: true);                                    // 重新登记自动登记的 {id}
        theme.Assets.Style("p-extra", "assets/extra.css", dependsOn: ["p"], always: true);
        theme.Hooks.Filter(RenderHooks.BodyClass, static (classes, _) => classes + " season-autumn", id: "season");
    }
}

/// <summary>子主题的程序集：摘掉父主题的钩子与区块样式，再加自己的过滤器。</summary>
public sealed class ChildTheme : Theme
{
    public override void Configure(IThemeBuilder theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ThemeConfigureLog.Add($"{theme.Theme.Id}:{theme.Theme.ParentId ?? "-"}");
        theme.Hooks.Remove("p.season");
        Assert.True(theme.Blocks.RemoveStyle("core/button", "outline"));
        theme.Liquid.Filter("whisper", static (input, _, _) => ValueTask.FromResult<object?>((input as string ?? "").ToLowerInvariant() + "…"));
    }
}

/// <summary>想挂请求类钩子的主题：Shell 构建应当失败。</summary>
public sealed class RequestHookTheme : Theme
{
    public override void Configure(IThemeBuilder theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        theme.Hooks.On(RequestHooks.Resolved, static (_, _) => ValueTask.CompletedTask, id: "spy");
    }
}

/// <summary>插件登记 Liquid 过滤器与标签。</summary>
public sealed class LiquidPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Liquid.Filter("double", static (input, _, _) => ValueTask.FromResult<object?>((input as string ?? "") + (input as string ?? "")));
        shell.Liquid.Tag("badge", static (arguments, _) => ValueTask.FromResult("<em class=\"badge\">" + (arguments[0] as string ?? "") + "</em>"));
    }
}

/// <summary>想占用核心过滤器名的插件：Shell 构建应当失败。</summary>
public sealed class CoreNamePlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Liquid.Filter("json", static (input, _, _) => ValueTask.FromResult<object?>(input));
    }
}

/// <summary>记录实际执行程序集的主题目录，并由目录内标记模拟安装副本启动失败。</summary>
public sealed class SafeModeSourceTheme : Theme
{
    public override void Configure(IThemeBuilder theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var source = File.ReadAllText(Path.Combine(theme.Theme.Directory, "source.txt"));
        ThemeConfigureLog.Add($"{theme.Theme.Id}:{source}");
        if (File.Exists(Path.Combine(theme.Theme.Directory, "broken.txt")))
        {
            throw new InvalidOperationException("安装主题启动失败");
        }

        theme.Liquid.Filter(theme.Theme.ParentId is null ? "parent_source" : "child_source", (input, _, _) => ValueTask.FromResult<object?>(source));
    }
}

/// <summary>
/// 主题程序集（父子 <c>Configure</c> 顺序；只放行呈现钩子与程序集加载的错误都在主题这一步失败）；
/// 仓库里的主题上：插件登记的 Liquid 扩展、主题预览 cookie、切换主题保留菜单、核心过滤器名不能占用。
/// </summary>
public sealed class ThemeAssemblyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 安装主题启动失败仅安全模式隔离整条主题链并禁用预览且修复后恢复()
    {
        ThemeConfigureLog.Clear();
        var themes = await CreateThemesAsync(
            ("p", """{ "id": "p", "name": "Parent", "version": "1.0.0" }"""),
            ("aurora", """{ "id": "aurora", "name": "Default", "version": "1.0.0", "parent": "p" }"""));
        var installs = Path.Combine(themes, ".installed");
        const string installedVersion = "2.0.0_12345678";
        try
        {
            foreach (var id in new[] { "p", "aurora" })
            {
                var bundled = Path.Combine(themes, id);
                var installed = Path.Combine(installs, id, installedVersion);
                Directory.CreateDirectory(installed);
                await File.WriteAllTextAsync(Path.Combine(installs, id, ThemeDirectory.CurrentFileName), installedVersion, Ct);
                await File.WriteAllTextAsync(Path.Combine(installed, "theme.json"), File.ReadAllText(Path.Combine(bundled, "theme.json")).Replace("1.0.0", "2.0.0", StringComparison.Ordinal), Ct);
                foreach (var (directory, source) in new[] { (bundled, "bundled"), (installed, "installed") })
                {
                    Directory.CreateDirectory(Path.Combine(directory, "assets"));
                    Directory.CreateDirectory(Path.Combine(directory, "templates"));
                    Directory.CreateDirectory(Path.Combine(directory, "layouts"));
                    await File.WriteAllTextAsync(Path.Combine(directory, "source.txt"), source, Ct);
                    await File.WriteAllTextAsync(Path.Combine(directory, "assets", "main.css"), $"/* {source}:{id} */", Ct);
                    if (id == "p")
                    {
                        await File.WriteAllTextAsync(Path.Combine(directory, "layouts", "base.liquid"), $"<html><head>{{% head %}}</head><body>{source}-layout:{{{{ '' | parent_source }}}}:{{% renderbody %}}{{% footer %}}</body></html>", Ct);
                        await File.WriteAllTextAsync(Path.Combine(directory, "templates", "index.liquid"), $"{{% layout 'base' %}}{source}-template:{{{{ '' | child_source }}}}", Ct);
                    }
                }
            }

            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync(
                [typeof(PostsPlugin)],
                kernel => kernel.Services.Configure<ThemingOptions>(o =>
                {
                    o.InstallDirectory = installs;
                    o.AssemblyTypes["p"] = typeof(SafeModeSourceTheme);
                    o.AssemblyTypes["aurora"] = typeof(SafeModeSourceTheme);
                }),
                "aurora", themes, install: true, Ct,
                services => services.AddSingleton<IWebHostEnvironment>(new ThemeTestWebEnvironment(themes)));
            await SeedAsync(site);
            var users = await TestUsers.CreateAsync(site, Ct);
            var cookie = PreviewCookie(site, "p", users.Admin.GetUserId()!.Value, factory.Fixture.Clock.GetUtcNow().AddHours(1));
            Assert.False(site.Shell.Services.GetRequiredService<ShellBuildContext>().IsSafeMode);
            Assert.Equal(["p:installed", "aurora:installed"], ThemeConfigureLog.Entries);
            await AssertThemeSourceAsync(site, "installed", installedVersion);

            // 同一次启动失败后的回退才能进入安全模式；正常重建失败保留当前 Shell。
            var broken = Path.Combine(installs, "aurora", installedVersion, "broken.txt");
            await File.WriteAllTextAsync(broken, "broken", Ct);
            Assert.False((await Reload(site, "aurora")).Succeeded);
            Assert.False(site.Shell.IsSafeMode);
            Assert.False(site.Shell.Services.GetRequiredService<ShellBuildContext>().IsSafeMode);
            ThemeConfigureLog.Clear();
            Assert.True((await site.ShellHost.BootAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1 }, Ct)).Succeeded);
            Assert.True(site.Shell.IsSafeMode);
            Assert.True(site.Shell.Services.GetRequiredService<ShellBuildContext>().IsSafeMode);
            Assert.Equal(ShellBuildStep.Theme, site.ShellHost.SafeMode!.Error.Step);
            Assert.Equal("aurora", site.ShellHost.SafeMode.Error.PluginId);
            Assert.Equal(["p:installed", "aurora:installed", "p:bundled", "aurora:bundled"], ThemeConfigureLog.Entries);
            Assert.All(site.Shell.Services.GetRequiredService<ThemeDirectory>().ResolveChain("aurora"), static t => Assert.Equal(ThemeOrigin.Bundled, t.Origin));
            await AssertThemeSourceAsync(site, "bundled", "1.0.0");

            // 管理目录仍然能发现安装副本，前台执行目录则被隔离。
            var hostDirectory = site.HostServices.GetRequiredService<ThemeDirectory>();
            Assert.Equal(ThemeOrigin.Installed, hostDirectory.Find("aurora")!.Origin);
            Assert.True(hostDirectory.Find("aurora")!.ShadowsBundled);
            Assert.Equal("2.0.0", site.Shell.Services.GetRequiredService<IThemeCatalog>().Find("aurora")!.Version);
            var preview = await SendAsync(site, "/", users.Admin, cookie);
            Assert.Equal(200, preview.StatusCode);
            Assert.Contains("bundled-template:bundled", preview.Body, StringComparison.Ordinal);
            var denied = await Assert.ThrowsAsync<ShellBuildException>(() => site.ShellHost.GetPreviewAsync("aurora", Ct));
            Assert.Equal(ShellBuildStep.Theme, denied.Step);
            await Assert.ThrowsAsync<ShellBuildException>(() => site.ShellHost.GetPreviewAsync("aurora", [], Ct));
            Assert.Equal(0, site.ShellHost.PreviewCount);
            Assert.Equal(4, ThemeConfigureLog.Entries.Count);
            Assert.Equal(404, (await site.SendAsync($"/_themes/aurora/{installedVersion}/main.css", Ct)).StatusCode);

            // 修复安装副本后，显式正常重建重新启用安装主题及预览。
            File.Delete(broken);
            ThemeConfigureLog.Clear();
            Assert.True((await Reload(site, "aurora")).Succeeded);
            Assert.False(site.Shell.IsSafeMode);
            Assert.False(site.Shell.Services.GetRequiredService<ShellBuildContext>().IsSafeMode);
            Assert.Null(site.ShellHost.SafeMode);
            Assert.Equal(["p:installed", "aurora:installed"], ThemeConfigureLog.Entries);
            await AssertThemeSourceAsync(site, "installed", installedVersion);
            Assert.False((await site.ShellHost.GetPreviewAsync("aurora", Ct)).IsSafeMode);
            Assert.Equal(1, site.ShellHost.PreviewCount);
        }
        finally
        {
            TryDelete(themes);
        }
    }

    private static async Task AssertThemeSourceAsync(TestSite site, string source, string version)
    {
        var response = await site.SendAsync("/", Ct);
        Assert.Equal(200, response.StatusCode);
        Assert.Contains($"{source}-layout:{source}:", response.Body, StringComparison.Ordinal);
        Assert.Contains($"{source}-template:{source}", response.Body, StringComparison.Ordinal);
        foreach (var id in new[] { "p", "aurora" })
        {
            var url = $"/_themes/{id}/{version}/main.css";
            Assert.Contains(url, response.Body, StringComparison.Ordinal);
            var asset = await site.SendAsync(url, Ct);
            Assert.Equal(200, asset.StatusCode);
            Assert.Equal($"/* {source}:{id} */", asset.Body);
        }
    }

    /// <summary>给内存站点启用真实主题静态文件管线的最小 Web 环境。</summary>
    private sealed class ThemeTestWebEnvironment(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = typeof(ThemeAssemblyTests).Assembly.GetName().Name!;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = root;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Fact]
    public async Task 主题程序集父先子后配置并可按ID移除()
    {
        // 父主题 p 登记过滤器 / 标签 / 区块样式 / 样板目录 / 资源 / 呈现钩子，子主题 c 按完整 ID 摘掉父主题的钩子与一个区块样式
        ThemeConfigureLog.Clear();
        var themes = await CreateThemesAsync(
            ("p", """{ "id": "p", "name": "P", "version": "1.0.0", "blockStyles": { "core/post-terms": [{ "name": "pill", "label": "父主题药丸" }, { "name": "inherited", "label": "继承样式" }] } }"""),
            ("c", """{ "id": "c", "name": "C", "version": "2.0.0", "parent": "p", "blockStyles": { "core/post-terms": [{ "name": "pill", "label": "子主题药丸" }] } }"""));
        try
        {
            Directory.CreateDirectory(Path.Combine(themes, "p", "assets"));
            Directory.CreateDirectory(Path.Combine(themes, "p", "layouts"));
            Directory.CreateDirectory(Path.Combine(themes, "p", "templates"));
            Directory.CreateDirectory(Path.Combine(themes, "p", "extra"));
            Directory.CreateDirectory(Path.Combine(themes, "c", "assets"));
            await File.WriteAllTextAsync(Path.Combine(themes, "p", "assets", "main.css"), "body{color:#111}", Ct);
            await File.WriteAllTextAsync(Path.Combine(themes, "p", "assets", "extra.css"), ".extra{color:#222}", Ct);
            await File.WriteAllTextAsync(Path.Combine(themes, "c", "assets", "main.css"), "body{color:#333}", Ct);
            await File.WriteAllTextAsync(
                Path.Combine(themes, "p", "extra", "card.json"),
                """{ "v": 1, "blocks": [ { "type": "core/paragraph", "attrs": { "text": "卡片段落" } } ] }""",
                Ct);
            await File.WriteAllTextAsync(
                Path.Combine(themes, "p", "layouts", "base.liquid"),
                """
                <!doctype html>
                <html lang="{{ site.locale }}">
                <head>{% head %}</head>
                <body class="{{ request.body_class }}">
                <main>{% renderbody %}</main>
                {% footer %}
                </body>
                </html>
                """,
                Ct);
            await File.WriteAllTextAsync(
                Path.Combine(themes, "p", "templates", "index.liquid"),
                "{% layout 'base' %}<p class=\"shout\">{{ 'hi' | shout }}</p>{% greeting 'world', name: site.name %}{% blocks 'card' %}<span class=\"whisper\">{{ 'X' | whisper }}</span>",
                Ct);

            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync(
                [typeof(PostsPlugin)],
                static kernel => kernel.Services.Configure<ThemingOptions>(static o =>
                {
                    o.AssemblyTypes["p"] = typeof(ParentTheme);
                    o.AssemblyTypes["c"] = typeof(ChildTheme);
                }),
                "c",
                themes,
                Ct);
            await SeedAsync(site);

            // 父先子后，子主题拿到的 ParentId 是 p
            Assert.Equal(["p:-", "c:p"], ThemeConfigureLog.Entries);

            var response = await site.SendAsync("/", Ct);
            Assert.Equal(200, response.StatusCode);
            var html = response.Body;
            Assert.Contains("<p class=\"shout\">HI!</p>", html, StringComparison.Ordinal);                 // 父主题的过滤器
            Assert.Contains("<b>hello world / 程序集站</b>", html, StringComparison.Ordinal);               // 父主题的标签（位置参数 + 具名参数）
            Assert.Contains("<p>卡片段落</p>", html, StringComparison.Ordinal);                             // 额外样板目录里的 card.json
            Assert.Contains("<span class=\"whisper\">x…</span>", html, StringComparison.Ordinal);          // 子主题的过滤器

            // 重新登记的 {id} 样式仍在父主题的位置上，依赖它的 p-extra 随后，子主题的约定样式也在
            const string parent = "id=\"p-css\"";
            const string extra = "id=\"p-extra-css\"";
            Assert.Contains(parent, html, StringComparison.Ordinal);
            Assert.Contains(extra, html, StringComparison.Ordinal);
            Assert.True(html.IndexOf(parent, StringComparison.Ordinal) < html.IndexOf(extra, StringComparison.Ordinal), "p 应在依赖它的 p-extra 之前");
            Assert.Contains("href=\"/_themes/p/1.0.0/extra.css\"", html, StringComparison.Ordinal);
            Assert.Contains("id=\"c-css\"", html, StringComparison.Ordinal);

            // 子主题摘掉了父主题的 render.body_class 处理器
            Assert.DoesNotContain("season-autumn", html, StringComparison.Ordinal);

            var separators = site.Shell.Services.GetRequiredService<IBlockStyleRegistry>().For("core/separator");
            Assert.Equal("主题宽线", Assert.Single(separators, static style => style.Name == "wide").Label);
            Assert.Contains(separators, static style => style.Name == "dots");
            var styles = site.Shell.Services.GetRequiredService<IBlockStyleRegistry>().For("core/button");
            Assert.Equal(["fill"], styles.Select(static s => s.Name));
            Assert.Equal("p", styles[0].PluginId);
            var declared = site.Shell.Services.GetRequiredService<IBlockStyleRegistry>().For("core/post-terms");
            var overridden = Assert.Single(declared, static style => style.Name == "pill");
            Assert.Equal("子主题药丸", overridden.Label);
            Assert.Equal("c", overridden.PluginId);
            Assert.Equal("p", Assert.Single(declared, static style => style.Name == "inherited").PluginId);
        }
        finally
        {
            TryDelete(themes);
        }
    }

    [Fact]
    public async Task 主题只能挂呈现类钩子且程序集加载的错误在主题这一步失败()
    {
        // theme.json 里的 assembly：目录外的路径清单就不合法（主题整个不可见），文件缺失与没有入口类在主题这一步失败
        var themes = await CreateThemesAsync(
            ("good", """{ "id": "good", "name": "Good", "version": "1.0.0" }"""),
            ("spy", """{ "id": "spy", "name": "Spy", "version": "1.0.0" }"""),
            ("bad-path", """{ "id": "bad-path", "name": "Bad path", "version": "1.0.0", "assembly": "../x.dll" }"""),
            ("bad-missing", """{ "id": "bad-missing", "name": "Bad missing", "version": "1.0.0", "assembly": "missing.dll" }"""),
            ("bad-sdk", """{ "id": "bad-sdk", "name": "Bad sdk", "version": "1.0.0", "assembly": "Sdk.dll" }"""));
        try
        {
            File.Copy(typeof(Theme).Assembly.Location, Path.Combine(themes, "bad-sdk", "Sdk.dll"));
            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync(
                [typeof(PostsPlugin)],
                static kernel => kernel.Services.Configure<ThemingOptions>(static o => o.AssemblyTypes["spy"] = typeof(RequestHookTheme)),
                "good",
                themes,
                Ct);

            // —— 步骤：主题程序集挂 request.* 钩子，Shell 构建在主题这一步失败，错误带着主题 ID ——
            var spy = await Reload(site, "spy");
            Assert.False(spy.Succeeded);
            Assert.Equal(ShellBuildStep.Theme, spy.Error!.Step);
            Assert.Equal("spy", spy.Error.PluginId);
            Assert.Contains("render.*", spy.Error.Message, StringComparison.Ordinal);
            Assert.Contains("request.resolved", spy.Error.Message, StringComparison.Ordinal);

            // 旧 Shell 继续服务
            Assert.Equal("good", site.Shell.Descriptor.Theme);

            // —— 步骤：../x.dll 清单校验就把主题挡掉了，主题目录里找不到它，Shell 照常构建，由运行时报告缺主题 ——
            var directory = new ThemeDirectory(Options.Create(new ThemingOptions { Path = themes }));
            Assert.Null(directory.Find("bad-path"));
            Assert.True((await Reload(site, "bad-path")).Succeeded);

            // 加载器自己的「必须在主题目录里」：清单绕不过去，直接喂给它
            var loader = new ThemeAssemblyLoader(Options.Create(new ThemingOptions()), NullLogger<ThemeAssemblyLoader>.Instance);
            var outside = new ThemeInfo(new ThemeManifest { Id = "bad-path", Name = "Bad path", Version = "1.0.0", Assembly = "../x.dll" }, Path.Combine(themes, "bad-path"));
            Assert.Contains("必须在主题目录里", Assert.Throws<InvalidOperationException>(() => loader.FindEntryType(outside)).Message, StringComparison.Ordinal);

            // —— 步骤：文件缺失与没有入口类 ——
            var missing = await Reload(site, "bad-missing");
            Assert.False(missing.Succeeded);
            Assert.Equal(ShellBuildStep.Theme, missing.Error!.Step);
            Assert.Equal("bad-missing", missing.Error.PluginId);
            Assert.Contains("不存在", missing.Error.Message, StringComparison.Ordinal);

            var noEntry = await Reload(site, "bad-sdk");
            Assert.False(noEntry.Succeeded);
            Assert.Equal(ShellBuildStep.Theme, noEntry.Error!.Step);
            Assert.Equal("bad-sdk", noEntry.Error.PluginId);
            Assert.Contains("没有 Theme 的子类", noEntry.Error.Message, StringComparison.Ordinal);
        }
        finally
        {
            TryDelete(themes);
        }
    }

    [Fact]
    public async Task 插件Liquid扩展预览cookie切换主题保留菜单且核心名不能占用()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(LiquidPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await SeedAsync(site);

        // —— 步骤：插件登记的 Liquid 过滤器与标签在模板里可用 ——
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>();
            var saved = await store.SaveAsync("aurora", "templates/index.liquid", "{% layout 'base' %}<p>{{ 'ab' | double }}</p>{% badge 'new' %}", Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }

        var html = (await site.SendAsync("/", Ct)).Body;
        Assert.Contains("<p>abab</p>", html, StringComparison.Ordinal);
        Assert.Contains("<em class=\"badge\">new</em>", html, StringComparison.Ordinal);

        // —— 步骤：预览 cookie 只对签发用户有效，且随 Shell 重建丢弃 ——
        var now = factory.Fixture.Clock.GetUtcNow();
        var adminId = users.Admin.GetUserId()!.Value;

        // 签发给管理员、主题 starter：前台由预览 Shell 渲染（starter 没有 assets/main.css，aurora 的样式不出现）
        var valid = PreviewCookie(site, "starter", adminId, now.AddHours(1));
        var preview = await SendAsync(site, "/", users.Admin, valid);
        Assert.Equal(200, preview.StatusCode);
        Assert.DoesNotContain("id=\"aurora-css\"", preview.Body, StringComparison.Ordinal);
        Assert.Contains("<header><a href=\"/\">程序集站</a>", preview.Body, StringComparison.Ordinal);   // starter 的首页（缺的模板由核心兜底）
        Assert.Equal(1, site.ShellHost.PreviewCount);

        // 同一个 cookie 换别人：不预览（也不删 cookie——可能是同一浏览器换了账号）
        var other = await SendAsync(site, "/", users.Editor, valid);
        Assert.Contains("id=\"aurora-css\"", other.Body, StringComparison.Ordinal);
        Assert.Equal(1, site.ShellHost.PreviewCount);

        // 过期的 cookie：真实站点 + 删 cookie
        var expired = await SendAsync(site, "/", users.Admin, PreviewCookie(site, "starter", adminId, now.AddMinutes(-1)));
        Assert.Contains("id=\"aurora-css\"", expired.Body, StringComparison.Ordinal);
        Assert.Contains(ThemePreviewService.CookieName + "=;", expired.Headers.SetCookie.ToString(), StringComparison.Ordinal);

        // 主题已不存在：真实站点 + 删 cookie
        var gone = await SendAsync(site, "/", users.Admin, PreviewCookie(site, "nope", adminId, now.AddHours(1)));
        Assert.Contains("id=\"aurora-css\"", gone.Body, StringComparison.Ordinal);
        Assert.Contains(ThemePreviewService.CookieName + "=;", gone.Headers.SetCookie.ToString(), StringComparison.Ordinal);

        // /api 不分发：带不带预览 cookie 都是真实站点的回答
        var api = await SendAsync(site, "/api/v1/settings/site", users.Admin, valid);
        var plain = await SendAsync(site, "/api/v1/settings/site", users.Admin, null);
        Assert.Equal(200, api.StatusCode);
        Assert.Equal(plain.Body, api.Body);

        // 当前 Shell 重建：预览 Shell 一并丢弃
        Assert.True((await site.ShellHost.ReloadAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1 }, Ct)).Succeeded);
        Assert.Equal(0, site.ShellHost.PreviewCount);

        // —— 步骤：菜单按位置存在库里，不随主题走：换主题、换回来都还在 ——
        await using (var scope = site.CreateScope())
        {
            var menus = scope.ServiceProvider.GetRequiredService<IMenuStore>();
            var saved = await menus.SaveAsync(
                new MenuDraft
                {
                    Name = "主菜单",
                    Slug = "main",
                    Locations = ["primary"],
                    Items = [new MenuItemDraft(MenuItemKinds.Url) { Label = "首页", Url = "/" }],
                },
                Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
            Assert.Equal(["primary"], saved.Menu!.Locations);
        }

        Assert.True((await Reload(site, "starter")).Succeeded);
        await AssertMenuAsync(site);

        Assert.True((await Reload(site, "aurora")).Succeeded);
        await AssertMenuAsync(site);

        // —— 步骤：核心过滤器名不能占用，插件 Configure 抛异常，Shell 构建在 Configure 这一步失败 ——
        var result = await site.ReloadAsync([typeof(PostsPlugin), typeof(LiquidPlugin), typeof(CoreNamePlugin)], Ct);
        Assert.False(result.Succeeded);
        Assert.Equal(ShellBuildStep.Configure, result.Error!.Step);
        Assert.Contains("是核心的，不能占用", result.Error.Message, StringComparison.Ordinal);
    }

    private static async Task AssertMenuAsync(TestSite site)
    {
        await using var scope = site.CreateScope();
        var menus = scope.ServiceProvider.GetRequiredService<IMenuStore>();
        Assert.Equal("主菜单", (await menus.ForLocationAsync("primary", Ct))!.Name);
        var resolved = await menus.ResolveAsync("primary", Ct);
        Assert.Equal(["首页"], resolved.Select(static i => i.Label));
        Assert.Equal("/", Assert.Single(resolved).Url);
    }

    private static Task<ShellReloadResult> Reload(TestSite site, string theme) =>
        site.ShellHost.ReloadAsync(site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1, Theme = theme }, Ct);

    private static Task<TestResponse> SendAsync(TestSite site, string path, System.Security.Claims.ClaimsPrincipal user, string? cookie) =>
        site.SendAsync(
            new TestRequest(path)
            {
                User = user,
                Headers = cookie is null
                    ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = ThemePreviewService.CookieName + "=" + cookie },
            },
            Ct);

    private static string PreviewCookie(TestSite site, string themeId, long userId, DateTimeOffset expires) =>
        site.HostServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector(ThemePreviewService.Purpose)
            .Protect(string.Join('|', themeId, userId.ToString(CultureInfo.InvariantCulture), expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));

    private static async Task<string> CreateThemesAsync(params (string Id, string Manifest)[] themes)
    {
        var root = Path.Combine(Path.GetTempPath(), "netpress-tests", $"assembly-themes-{Guid.NewGuid():N}");
        foreach (var (id, manifest) in themes)
        {
            Directory.CreateDirectory(Path.Combine(root, id));
            await File.WriteAllTextAsync(Path.Combine(root, id, "theme.json"), manifest, Ct);
        }

        return root;
    }

    /// <summary>删临时主题目录；加载过的主题程序集文件还被锁着时留给系统临时目录清理。</summary>
    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static async Task SeedAsync(TestSite site)
    {
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("程序集站", "https://example.test/", "zh-CN", "Asia/Shanghai", cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        _ = await store.SaveAsync(new ContentDraft("post") { Title = "Hello World", Status = ContentStatus.Published, Body = BlockTree.FromText("你好，世界"), Excerpt = "第一篇" }, Ct);
    }
}
