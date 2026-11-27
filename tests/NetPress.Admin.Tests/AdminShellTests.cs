using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Services;
using NetPress.Kernel.Shells;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.UI;

namespace NetPress.Admin.Tests;

/// <summary>后台外壳（35 G1 / P01 / P02 / P28）：登录 / 登出 / 找不到页一条场景；管理员 / 作者 / 订阅者 / 编辑按能力看到的菜单与仪表盘一条；
/// 插件登记的菜单项、命令与页面（含当前地址点亮）一条；样板页按能力开放。</summary>
public sealed partial class AdminShellTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 根组件读取格式后登录页才读取成员资格()
    {
        var settings = new YieldingGeneralSettings();
        await using var site = await AdminSite.CreateAsync([], services =>
            services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(
                (shell, _) =>
                {
                    shell.AddAntiforgery(options => options.HeaderName = "X-Custom-Csrf");
                    shell.AddScoped<IGeneralSettings>(_ => settings);
                })), Ct);

        var page = await site.GetAsync(AdminPaths.Login, cancellationToken: Ct);

        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Equal(2, settings.ReadCount);
        Assert.False(settings.ConcurrentRead);
        Assert.Contains("name=\"np-csrf\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-header=\"X-Custom-Csrf\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"np-week-start\" content=\"4\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/register\">注册</a>", page.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 登录登出与找不到页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        // —— 步骤：匿名访问后台跳到后台登录页并带回跳地址 ——
        var response = await site.GetAsync("/admin", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal("/admin/login?returnUrl=%2Fadmin", response.Headers.Location.ToString());

        var deep = await site.GetAsync("/admin/posts?status=pending", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, deep.StatusCode);
        Assert.Equal("/admin/login?returnUrl=" + Uri.EscapeDataString("/admin/posts?status=pending"), deep.Headers.Location.ToString());

        // —— 步骤：登录页是静态表单提交到账户端点并能回显错误 ——
        var page = await site.GetAsync("/admin/login?returnUrl=%2Fadmin%2Fposts", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("action=\"/account/login\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"failureUrl\" value=\"/admin/login\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"returnUrl\" value=\"/admin/posts\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"__RequestVerificationToken\"", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("np-banner--danger", page.Body, StringComparison.Ordinal);
        Assert.Contains("<html lang=\"zh-CN\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("/_content/NetPress.UI/npui.css?v=", page.Body, StringComparison.Ordinal);
        Assert.Contains("_framework/blazor.web.js", page.Body, StringComparison.Ordinal);

        // 带错误标记回显：横幅 + 登录名回填
        var failed = await site.GetAsync("/admin/login?error=1&userName=zhou", cancellationToken: Ct);
        Assert.Contains("np-banner--danger", failed.Body, StringComparison.Ordinal);
        Assert.Contains("登录名或密码不对", failed.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"zhou\"", failed.Body, StringComparison.Ordinal);

        // 已登录的人打开登录页直接回后台（Blazor 的跳转是绝对地址）
        var signedIn = await site.GetAsync("/admin/login?returnUrl=%2Fadmin", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status302Found, signedIn.StatusCode);
        Assert.EndsWith("/admin", signedIn.Headers.Location.ToString(), StringComparison.Ordinal);

        // —— 步骤：密码错误从账户端点回到后台登录页，密码对了签 cookie ——
        var login = await site.GetAsync("/admin/login", cancellationToken: Ct);
        var loginToken = TokenPattern().Match(login.Body).Groups[1].Value;
        var loginCookie = login.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["userName"] = "admin",
            ["password"] = "wrong",
            ["returnUrl"] = "/admin",
            ["failureUrl"] = "/admin/login",
            ["__RequestVerificationToken"] = loginToken,
        };
        var wrong = await site.FormAsync("/account/login", fields, headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = loginCookie }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, wrong.StatusCode);
        Assert.Equal("/admin/login?error=1&userName=admin&returnUrl=%2Fadmin", wrong.Headers.Location.ToString());

        // 密码对了：签 cookie 并回到 returnUrl
        fields["password"] = AdminSite.Password;
        var ok = await site.FormAsync("/account/login", fields, headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = loginCookie }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, ok.StatusCode);
        Assert.Equal("/admin", ok.Headers.Location.ToString());
        Assert.Contains(ok.Headers.SetCookie, static c => c!.StartsWith("np_auth=", StringComparison.Ordinal));

        // —— 步骤：退出后回到后台登录页 ——
        var dashboard = await site.GetAsync("/admin", site.Admin, Ct);
        var token = TokenPattern().Match(dashboard.Body).Groups[1].Value;
        var cookie = dashboard.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var logout = await site.FormAsync("/account/logout", new Dictionary<string, string>(StringComparer.Ordinal) { ["returnUrl"] = "/admin/login", ["__RequestVerificationToken"] = token }, site.Admin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie }, Ct);
        Assert.Equal(StatusCodes.Status302Found, logout.StatusCode);
        Assert.Equal("/admin/login", logout.Headers.Location.ToString());

        // —— 步骤：旧后台路径保留 302 兼容重定向与查询串，且新路径正确点亮侧栏 ——
        foreach (var (legacy, canonical) in new (string Legacy, string Canonical)[]
        {
            ("/admin/content/post?status=pending", "/admin/posts?status=pending"),
            ("/admin/content/post/new", "/admin/posts/new"),
            ("/admin/content/page", "/admin/pages"),
            ("/admin/content/pattern", "/admin/patterns/manage"),
            ("/admin/design/patterns?source=theme", "/admin/patterns?source=theme"),
            ("/admin/terms/category", "/admin/categories"),
            ("/admin/terms/tag?q=a", "/admin/tags?q=a"),
            ("/admin/themes/current/settings?tab=styles", "/admin/themes/settings?tab=styles"),
            ("/admin/themes/current/design/templates?view=table", "/admin/templates?view=table"),
            ("/admin/themes/current/regions", "/admin/regions"),
        })
        {
            var redirect = await site.GetAsync(legacy, site.Admin, Ct);
            Assert.Equal(StatusCodes.Status302Found, redirect.StatusCode);
            Assert.EndsWith(canonical, redirect.Headers.Location.ToString(), StringComparison.Ordinal);
        }

        var categories = await site.GetAsync("/admin/categories", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, categories.StatusCode);
        Assert.Matches("<li class=\"np-menu__top has-sub is-current\" data-np-nav=\"content:post\"", categories.Body);
        Assert.Matches("<li class=\"is-current\" data-np-nav=\"terms:category:post\">\\s*<a href=\"/admin/categories\" aria-current=\"page\"", categories.Body);

        // —— 步骤：后台下没有的地址返回后台的找不到页 ——
        var missing = await site.GetAsync("/admin/no/such/page", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status404NotFound, missing.StatusCode);
        Assert.Contains("找不到这一页", missing.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"dashboard\"", missing.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 各角色看到的菜单与仪表盘()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);

        // —— 步骤：管理员看到仪表盘与完整菜单 ——
        var response = await site.GetAsync("/admin", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">仪表盘</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<title>仪表盘 · ", html, StringComparison.Ordinal);
        foreach (var id in new[] { "dashboard", "content:post", "content:post:all", "content:post:new", "terms:category:post", "terms:tag:post", "content:page", "media", "appearance", "content:pattern", "plugins", "users", "users:all", "roles", "settings:site", "tools", "diagnostics" })
        {
            Assert.Contains($"data-np-nav=\"{id}\"", html, StringComparison.Ordinal);
        }

        // 样板挂在「外观」下（同 WordPress 的外观 → 样板），只有一项，没有自己的全部 / 新建子项
        Assert.Matches("(?s)data-np-nav=\"appearance\".*data-np-nav=\"content:pattern\".*data-np-nav=\"plugins\"", html);
        Assert.DoesNotContain("data-np-nav=\"content:pattern:new\"", html, StringComparison.Ordinal);

        // 「设置」下有「常规」「撰写」「固定链接」（同 WordPress 的 options-general / options-writing / options-permalink）：父级带子菜单，点父级进第一个子页
        Assert.Matches("(?s)<li class=\"np-menu__top has-sub\" data-np-nav=\"settings\" style=\"--np-vt: np-menu-settings\">\\s*<a class=\"np-menu__link\" href=\"/admin/settings\"", html);
        Assert.Contains("data-np-nav=\"settings:writing\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/settings/writing\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"settings:permalinks\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/settings/permalinks\"", html, StringComparison.Ordinal);
        // 仪表盘是当前项；文章这一组不是当前项（子菜单悬停弹出）；段与段之间是分隔线，没有分组标题（同 WordPress）
        Assert.Contains("data-np-nav=\"dashboard\"", html, StringComparison.Ordinal);
        Assert.Matches("<li class=\"np-menu__top is-current\" data-np-nav=\"dashboard\" style=\"--np-vt: np-menu-dashboard\">\\s*<a class=\"np-menu__link\" href=\"/admin\" aria-current=\"page\"", html);
        Assert.Contains("<li class=\"np-menu__sep\" aria-hidden=\"true\"></li>", html, StringComparison.Ordinal);
        Assert.DoesNotContain(">内容</div>", html, StringComparison.Ordinal);
        // 一级项的视图过渡名：id 里的冒号转成 _3a_
        Assert.Contains("<li class=\"np-menu__top has-sub\" data-np-nav=\"content:post\" style=\"--np-vt: np-menu-content_3a_post\">", html, StringComparison.Ordinal);

        // 管理栏：站点名、「新建」下拉里有文章与页面、「您好，显示名」、注销表单带回跳
        Assert.Contains("<span class=\"np-ab__label\">新建</span>", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/posts/new\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/pages/new\"", html, StringComparison.Ordinal);
        Assert.Contains("admin显示名", html, StringComparison.Ordinal);
        Assert.Contains("action=\"/account/logout\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"returnUrl\" value=\"/admin/login\"", html, StringComparison.Ordinal);

        // 仪表盘小工具（照 index.php）：站点健康状态（site:diagnostics）、概览、动态、快速草稿；命令面板数据
        Assert.Contains("站点健康状态", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/diagnostics\">站点健康界面</a>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-dash-glance-title\">概览</h2>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-dash-activity-title\">动态</h2>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-dash-quick-draft-title\">快速草稿</h2>", html, StringComparison.Ordinal);
        Assert.Contains("data-np-dash-box=\"glance\"", html, StringComparison.Ordinal);
        Assert.Contains("action=\"/admin/_actions/quick-draft\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"np-cmdk-data\"", html, StringComparison.Ordinal);
        Assert.Contains("\"id\":\"new:post\"", html, StringComparison.Ordinal);
        Assert.Contains("\"id\":\"open:diagnostics\"", html, StringComparison.Ordinal);
        Assert.Contains("\"id\":\"plugins:check-updates\"", html, StringComparison.Ordinal);

        // —— 步骤：作者只看到自己能用的菜单与操作 ——
        var author = await site.GetAsync("/admin", site.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, author.StatusCode);
        var authorHtml = author.Body;
        Assert.Contains("data-np-nav=\"content:post\"", authorHtml, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"content:post:new\"", authorHtml, StringComparison.Ordinal);
        // 作者没有页面的能力、不能管理术语、看不到插件 / 设置 / 工具；评论只给能审核的人
        foreach (var id in new[] { "content:page", "terms:category:post", "appearance", "plugins", "settings", "tools", "roles", "users:all", "users:new", "comments" })
        {
            Assert.DoesNotContain($"data-np-nav=\"{id}\"", authorHtml, StringComparison.Ordinal);
        }

        // 作者的「用户」保留父菜单，子项为「个人资料」和「应用」。
        Assert.Contains("data-np-nav=\"account\"", authorHtml, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"users\"", authorHtml, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"users:applications\"", authorHtml, StringComparison.Ordinal);
        // 没有站点健康状态小工具；新建菜单只有文章
        Assert.DoesNotContain("站点健康状态", authorHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/admin/pages/new\"", authorHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("\"id\":\"plugins:check-updates\"", authorHtml, StringComparison.Ordinal);

        // 订阅者：仪表盘、个人资料与应用。
        var subscriber = await site.GetAsync("/admin", site.Subscriber, Ct);
        Assert.Equal(StatusCodes.Status200OK, subscriber.StatusCode);
        Assert.DoesNotContain("data-np-nav=\"content:post\"", subscriber.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"account\"", subscriber.Body, StringComparison.Ordinal);

        // —— 步骤：编辑看到概览里的文章与评论数 ——
        var editor = await site.GetAsync("/admin", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, editor.StatusCode);
        Assert.Contains("data-np-nav=\"comments\"", editor.Body, StringComparison.Ordinal);
        Assert.Contains("篇已发布的文章", editor.Body, StringComparison.Ordinal);
        Assert.Contains("0 条评论", editor.Body, StringComparison.Ordinal);
        Assert.Contains("还没有任何动态！", editor.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("站点健康状态", editor.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-nav=\"plugins\"", editor.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 插件登记的菜单命令与页面()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);

        // —— 步骤：插件登记的菜单项、命令与页面出现在外壳里 ——
        var admin = await site.GetAsync("/admin", site.Admin, Ct);
        var html = admin.Body;
        Assert.Contains("data-np-nav=\"acme\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"acme:calendar\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"acme:signups\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"settings:acme\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"post:acme\"", html, StringComparison.Ordinal);
        Assert.Contains("\"id\":\"acme:export\"", html, StringComparison.Ordinal);

        // 作者：Acme 只剩「日历」一项（报名要 site:settings），父级折成它；子项没有图标，所以名字与图标都沿用父级
        var author = await site.GetAsync("/admin", site.Author, Ct);
        Assert.Contains("data-np-nav=\"acme:calendar\"", author.Body, StringComparison.Ordinal);
        Assert.Matches("(?s)data-np-nav=\"acme:calendar\"[^>]*>\\s*<a class=\"np-menu__link\"[^>]*>\\s*<span class=\"np-menu__icon\"><svg[^>]*data-icon-fill=\"calendar\"[^>]*>.*?<span class=\"np-menu__name\">Acme 日历</span>", author.Body);
        Assert.DoesNotContain("data-np-nav=\"acme:signups\"", author.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-nav=\"settings:acme\"", author.Body, StringComparison.Ordinal);
        Assert.Contains("\"id\":\"acme:export\"", author.Body, StringComparison.Ordinal);

        // 插件页面要求登录；路由不在 /admin 下的插件页面不被映射
        Assert.Equal(StatusCodes.Status302Found, (await site.GetAsync("/admin/acme/calendar", cancellationToken: Ct)).StatusCode);
        var outside = await site.GetAsync("/acme/outside", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status404NotFound, outside.StatusCode);
        Assert.DoesNotContain("不该出现", outside.Body, StringComparison.Ordinal);
        var catalog = site.Site.Shell.Services.GetRequiredService<AdminPageCatalog>();
        Assert.Contains(catalog.Rejected, static p => p.Route == "/acme/outside");
        Assert.Contains(catalog.Pages, static p => p.Route == "/admin/acme/calendar");

        // —— 步骤：当前地址点亮对应的菜单项并展开子菜单 ——
        var calendar = await site.GetAsync("/admin/acme/calendar", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, calendar.StatusCode);
        Assert.Contains("Acme 日历页", calendar.Body, StringComparison.Ordinal);
        Assert.Contains("data-acme-user=\"", calendar.Body, StringComparison.Ordinal);
        // 父级 acme 点亮（子菜单在流里竖着展开），子项「日历」是当前页
        Assert.Matches("<li class=\"np-menu__top has-sub is-current\" data-np-nav=\"acme\" style=\"--np-vt: np-menu-acme\">\\s*<a class=\"np-menu__link\" href=\"/admin/acme/calendar\"", calendar.Body);
        Assert.Matches("<li class=\"is-current\" data-np-nav=\"acme:calendar\">\\s*<a href=\"/admin/acme/calendar\" aria-current=\"page\"", calendar.Body);
    }

    [Fact]
    public async Task 样板页按能力开放并渲染全部分节()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync("/admin/ui", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        for (var board = 1; board <= 14; board++)
        {
            Assert.Contains($"id=\"ui-c{board}\"", html, StringComparison.Ordinal);
        }

        Assert.Contains("class=\"np-btn np-btn--primary\"", html, StringComparison.Ordinal);
        Assert.Contains("np-dialog", html, StringComparison.Ordinal);

        // 两栏：左边目录（基础 → 组件 → 页面范式）链到每一节，新组件与页面范式各有锚点
        foreach (var anchor in (string[])["ui-color", "ui-type", "ui-size", "ui-icons", "ui-postbox", "ui-settings", "ui-table", "ui-pager", "ui-views", "ui-search", "ui-header", "ui-screen", "ui-p-list", "ui-p-publish", "ui-p-settings"])
        {
            Assert.Contains($"id=\"{anchor}\"", html, StringComparison.Ordinal);
            Assert.Contains($"href=\"#{anchor}\"", html, StringComparison.Ordinal);
        }

        Assert.Contains("href=\"#ui-c1\"", html, StringComparison.Ordinal);

        // 令牌值从令牌文件读、参数表从组件的 [Parameter] 反射（说明取 XML 注释），都不是手抄的
        Assert.Contains("--npa-accent", html, StringComparison.Ordinal);
        Assert.Contains(NpTokens.Resolve("--npa-accent")!, html, StringComparison.Ordinal);
        Assert.DoesNotContain("没有这个令牌", html, StringComparison.Ordinal);
        Assert.Contains("<code>Variant</code>", html, StringComparison.Ordinal);
        Assert.Contains("外观变体。", html, StringComparison.Ordinal);
        Assert.Contains("data-icon-fill=\"dashboard\"", html, StringComparison.Ordinal);

        // 作者没有 site:diagnostics：403 + 「没有权限」整页状态
        var author = await site.GetAsync("/admin/ui", site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, author.StatusCode);
        Assert.Contains("没有权限打开这一页", author.Body, StringComparison.Ordinal);
    }

    private sealed class YieldingGeneralSettings : IGeneralSettings
    {
        private bool _reading;

        public int ReadCount { get; private set; }

        public bool ConcurrentRead { get; private set; }

        public async Task<GeneralSettings> GetAsync(CancellationToken cancellationToken = default)
        {
            ConcurrentRead |= _reading;
            if (++ReadCount == 1)
            {
                _reading = true;
                // 让静态 SSR 的同步上下文先处理根组件首次渲染，无需用定时器等待。
                await Task.Yield();
                _reading = false;
            }

            return new GeneralSettings { Membership = true, WeekStart = DayOfWeek.Thursday };
        }

        public Task SaveAsync(GeneralSettings settings, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
