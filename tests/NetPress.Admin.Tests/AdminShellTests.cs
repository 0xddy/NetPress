using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Services;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.UI;

namespace NetPress.Admin.Tests;

/// <summary>后台外壳（35 G1 / P01 / P02 / P28）：登录跳转、仪表盘、按能力过滤的菜单、插件页面与菜单项、404。</summary>
public sealed partial class AdminShellTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 匿名访问后台跳到后台登录页并带回跳地址()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync("/admin", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal("/admin/login?returnUrl=%2Fadmin", response.Headers.Location.ToString());

        var deep = await site.GetAsync("/admin/content/post?status=pending", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, deep.StatusCode);
        Assert.Equal("/admin/login?returnUrl=" + Uri.EscapeDataString("/admin/content/post?status=pending"), deep.Headers.Location.ToString());
    }

    [Fact]
    public async Task 登录页是静态表单提交到账户端点并能回显错误()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var page = await site.GetAsync("/admin/login?returnUrl=%2Fadmin%2Fcontent%2Fpost", cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("action=\"/account/login\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"failureUrl\" value=\"/admin/login\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"returnUrl\" value=\"/admin/content/post\"", page.Body, StringComparison.Ordinal);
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
    }

    [Fact]
    public async Task 密码错误从账户端点回到后台登录页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var page = await site.GetAsync("/admin/login", cancellationToken: Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["userName"] = "admin",
            ["password"] = "wrong",
            ["returnUrl"] = "/admin",
            ["failureUrl"] = "/admin/login",
            ["__RequestVerificationToken"] = token,
        };
        var response = await site.FormAsync("/account/login", fields, headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal("/admin/login?error=1&userName=admin&returnUrl=%2Fadmin", response.Headers.Location.ToString());

        // 密码对了：签 cookie 并回到 returnUrl
        fields["password"] = AdminSite.Password;
        var ok = await site.FormAsync("/account/login", fields, headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status302Found, ok.StatusCode);
        Assert.Equal("/admin", ok.Headers.Location.ToString());
        Assert.Contains(ok.Headers.SetCookie, static c => c!.StartsWith("np_auth=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 管理员看到仪表盘与完整菜单()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var response = await site.GetAsync("/admin", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("<h1 class=\"np-h1\">仪表盘</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<title>仪表盘 · ", html, StringComparison.Ordinal);
        foreach (var id in new[] { "dashboard", "content:post", "content:post:all", "content:post:new", "terms:category:post", "terms:tag:post", "content:page", "media", "appearance", "plugins", "users", "users:all", "roles", "settings:site", "tools", "diagnostics" })
        {
            Assert.Contains($"data-np-nav=\"{id}\"", html, StringComparison.Ordinal);
        }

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
        Assert.Contains("href=\"/admin/content/post/new\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/content/page/new\"", html, StringComparison.Ordinal);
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
    }

    [Fact]
    public async Task 作者只看到自己能用的菜单与操作()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var response = await site.GetAsync("/admin", site.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var html = response.Body;
        Assert.Contains("data-np-nav=\"content:post\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"content:post:new\"", html, StringComparison.Ordinal);
        // 作者没有页面的能力、不能管理术语、看不到插件 / 设置 / 工具；评论只给能审核的人
        foreach (var id in new[] { "content:page", "terms:category:post", "appearance", "plugins", "settings", "tools", "roles", "users:all", "comments" })
        {
            Assert.DoesNotContain($"data-np-nav=\"{id}\"", html, StringComparison.Ordinal);
        }

        // 「用户」只剩「我的账户」一项：父级折成那一项，用它的图标
        Assert.Contains("data-np-nav=\"account\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-nav=\"users\"", html, StringComparison.Ordinal);
        Assert.Contains("data-icon-fill=\"account\"", html, StringComparison.Ordinal);
        // 没有站点健康状态小工具；新建菜单只有文章
        Assert.DoesNotContain("站点健康状态", html, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/admin/content/page/new\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("\"id\":\"plugins:check-updates\"", html, StringComparison.Ordinal);

        // 订阅者：只有仪表盘与我的账户
        var subscriber = await site.GetAsync("/admin", site.Subscriber, Ct);
        Assert.Equal(StatusCodes.Status200OK, subscriber.StatusCode);
        Assert.DoesNotContain("data-np-nav=\"content:post\"", subscriber.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"account\"", subscriber.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 编辑看到概览里的文章与评论数()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], Ct);
        var response = await site.GetAsync("/admin", site.Editor, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Contains("data-np-nav=\"comments\"", response.Body, StringComparison.Ordinal);
        Assert.Contains("篇已发布的文章", response.Body, StringComparison.Ordinal);
        Assert.Contains("0 条评论", response.Body, StringComparison.Ordinal);
        Assert.Contains("还没有任何动态！", response.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("站点健康状态", response.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-nav=\"plugins\"", response.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 当前地址点亮对应的菜单项并展开子菜单()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
        var response = await site.GetAsync("/admin/acme/calendar", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Contains("Acme 日历页", response.Body, StringComparison.Ordinal);
        Assert.Contains("data-acme-user=\"", response.Body, StringComparison.Ordinal);
        // 父级 acme 点亮（子菜单在流里竖着展开），子项「日历」是当前页
        Assert.Matches("<li class=\"np-menu__top has-sub is-current\" data-np-nav=\"acme\" style=\"--np-vt: np-menu-acme\">\\s*<a class=\"np-menu__link\" href=\"/admin/acme/calendar\"", response.Body);
        Assert.Matches("<li class=\"is-current\" data-np-nav=\"acme:calendar\">\\s*<a href=\"/admin/acme/calendar\" aria-current=\"page\"", response.Body);
    }

    [Fact]
    public async Task 插件登记的菜单项命令与页面出现在外壳里()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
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
    }

    [Fact]
    public async Task 后台下没有的地址返回后台的找不到页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var response = await site.GetAsync("/admin/no/such/page", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status404NotFound, response.StatusCode);
        Assert.Contains("找不到这一页", response.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-nav=\"dashboard\"", response.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 退出后回到后台登录页()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var page = await site.GetAsync("/admin", site.Admin, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var response = await site.FormAsync("/account/logout", new Dictionary<string, string>(StringComparer.Ordinal) { ["returnUrl"] = "/admin/login", ["__RequestVerificationToken"] = token }, site.Admin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie }, Ct);
        Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
        Assert.Equal("/admin/login", response.Headers.Location.ToString());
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

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
