using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using NetPress.Admin.Endpoints;
using NetPress.Modules.Posts;
using NetPress.Testing;

namespace NetPress.Admin.Tests;

/// <summary>
/// 主题页（35 P16）：卡片网格（当前主题高亮、截图或占位、父子与程序集标签）、预览与启用动作（经 ShellChanges 的长操作）、
/// 预览浮条（挂在 AdminLayout 里）、没有 <c>site:themes</c> 能力时 403、主题不存在时的提示。
/// </summary>
public sealed partial class ThemesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>临时主题目录：ink（当前，带截图）、paper（没有截图，纯文件）、glass（带程序集，不激活它——不需要真的 dll 就能列出来）。</summary>
    private static string SetUpThemes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "netpress-tests", $"admin-themes-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, "ink", "assets"));
        File.WriteAllText(Path.Combine(dir, "ink", "theme.json"), """{ "id": "ink", "name": "Ink", "version": "1.0.0", "description": "当前主题。" }""");
        File.WriteAllBytes(Path.Combine(dir, "ink", "assets", "screenshot.png"), [0x89, 0x50, 0x4E, 0x47]);
        Directory.CreateDirectory(Path.Combine(dir, "paper"));
        File.WriteAllText(Path.Combine(dir, "paper", "theme.json"), """{ "id": "paper", "name": "Paper", "version": "2.0.0", "description": "没有截图的主题。" }""");
        Directory.CreateDirectory(Path.Combine(dir, "glass"));
        File.WriteAllText(Path.Combine(dir, "glass", "theme.json"), """{ "id": "glass", "name": "Glass", "version": "0.1.0", "assembly": "Glass.Theme.dll" }""");
        return dir;
    }

    [Fact]
    public async Task 管理员看到主题卡片_当前主题高亮_截图或占位()
    {
        var dir = SetUpThemes();
        try
        {
            await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], dir, "ink", Ct);
            var response = await site.GetAsync("/admin/themes", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            var html = response.Body;
            Assert.Contains("<h1 class=\"np-h1\">主题</h1>", html, StringComparison.Ordinal);
            Assert.Contains("Ink", html, StringComparison.Ordinal);
            Assert.Contains("Paper", html, StringComparison.Ordinal);
            Assert.Contains("Glass", html, StringComparison.Ordinal);

            // 当前主题：截图地址 + 高亮 + 当前徽标
            Assert.Contains("/_themes/ink/1.0.0/screenshot.png", html, StringComparison.Ordinal);
            Assert.Contains("pg-theme is-active", html, StringComparison.Ordinal);
            Assert.Contains("已启用：", html, StringComparison.Ordinal);

            // 没有截图的主题：不出现它的截图地址（画占位图标）
            Assert.DoesNotContain("/_themes/paper/", html, StringComparison.Ordinal);

            // 带程序集：标签 + 启用要二次确认；长操作提示
            Assert.Contains("带程序集", html, StringComparison.Ordinal);
            Assert.Contains("这个主题带程序集，启用会重建站点运行时。", html, StringComparison.Ordinal);
            Assert.Contains("正在重建站点运行时…", html, StringComparison.Ordinal);

            // 预览 / 启用表单指向动作端点，带着主题 ID
            Assert.Contains("value=\"preview:paper\"", html, StringComparison.Ordinal);
            Assert.Contains("value=\"activate:paper\"", html, StringComparison.Ordinal);

            // 当前主题的「自定义」去主题设置；别的主题的设置 / 模板链接在详情浮层（?theme=）里
            Assert.Contains("href=\"/admin/themes/ink/settings\"", html, StringComparison.Ordinal);
            Assert.Contains("href=\"/admin/themes?theme=paper\"", html, StringComparison.Ordinal);
            var overlay = (await site.GetAsync("/admin/themes?theme=paper", site.Admin, Ct)).Body;
            Assert.Contains("role=\"dialog\"", overlay, StringComparison.Ordinal);
            Assert.Contains("href=\"/admin/themes/paper/settings\"", overlay, StringComparison.Ordinal);
            Assert.Contains("href=\"/admin/themes/paper/templates\"", overlay, StringComparison.Ordinal);
            Assert.Contains("value=\"activate:paper\"", overlay, StringComparison.Ordinal);

            // 每个主题的浮层都渲染出来（脚本就地切换）：?theme= 指定的显示，其余 hidden；列表页上全部 hidden
            Assert.Contains("data-np-theme-overlay=\"paper\">", overlay, StringComparison.Ordinal);
            Assert.Contains("data-np-theme-overlay=\"ink\" hidden>", overlay, StringComparison.Ordinal);
            Assert.Contains("data-np-theme-overlay=\"paper\" hidden>", html, StringComparison.Ordinal);
            Assert.Contains("data-np-theme-nav=\"next\"", overlay, StringComparison.Ordinal);

            // 没有脚本时的搜索：服务端照样筛（不匹配的卡片 hidden，计数跟着变）
            var searched = (await site.GetAsync("/admin/themes?q=paper", site.Admin, Ct)).Body;
            Assert.Contains("data-np-theme-count>1</span>", searched, StringComparison.Ordinal);
            Assert.Contains("hidden data-np-theme=\"ink\"", searched, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task 没有site_themes能力时403()
    {
        var dir = SetUpThemes();
        try
        {
            await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], dir, "ink", Ct);
            var response = await site.GetAsync("/admin/themes", site.Editor, Ct);
            Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
            Assert.Contains("没有权限打开这一页", response.Body, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task 开始预览后浮条出现_结束预览清掉提示cookie()
    {
        var dir = SetUpThemes();
        try
        {
            await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], dir, "ink", Ct);

            var start = await PostAsync(site, new Dictionary<string, string>(StringComparer.Ordinal) { ["action"] = "preview:paper" });
            Assert.Equal(StatusCodes.Status302Found, start.StatusCode);
            var previewCookie = CookiePair(start, "np_theme_preview");
            var hintCookie = CookiePair(start, "np_theme_preview_hint");

            // 带着两个 cookie 访问任意后台页：浮条显示主题名与剩余分钟
            var afterStart = await site.GetAsync(
                "/admin/users",
                site.Admin,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = previewCookie + "; " + hintCookie },
                Ct);
            Assert.Contains("正在预览", afterStart.Body, StringComparison.Ordinal);
            Assert.Contains("Paper", afterStart.Body, StringComparison.Ordinal);
            Assert.Contains("剩余", afterStart.Body, StringComparison.Ordinal);
            Assert.Contains("在新标签打开前台", afterStart.Body, StringComparison.Ordinal);

            // 不带这两个 cookie 的普通请求看不到浮条
            var withoutCookies = await site.GetAsync("/admin/users", site.Admin, Ct);
            Assert.DoesNotContain("正在预览", withoutCookies.Body, StringComparison.Ordinal);

            // 结束预览：两个 cookie 都在响应里过期
            var stop = await PostAsync(site, new Dictionary<string, string>(StringComparer.Ordinal) { ["action"] = "stop-preview" });
            Assert.Equal(StatusCodes.Status302Found, stop.StatusCode);
            Assert.True(IsExpired(SetCookieLine(stop, "np_theme_preview")));
            Assert.True(IsExpired(SetCookieLine(stop, "np_theme_preview_hint")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task 启用另一个主题后站点描述改变并闪存已生效()
    {
        var dir = SetUpThemes();
        try
        {
            await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], dir, "ink", Ct);
            var response = await PostAsync(site, new Dictionary<string, string>(StringComparer.Ordinal) { ["action"] = "activate:paper" });
            Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
            Assert.Equal("paper", site.Site.Shell.Descriptor.Theme);

            // 闪存是 cookie，交给前端 JS 弹 toast，不会出现在服务端渲染的 HTML 里，所以这里直接看 cookie 内容（JSON，中文按 \uXXXX 转义）
            var flashJson = System.Net.WebUtility.UrlDecode(SetCookieLine(response, "np_flash").Split('=', 2)[1].Split(';')[0]);
            using var flash = System.Text.Json.JsonDocument.Parse(flashJson);
            Assert.Equal("success", flash.RootElement.GetProperty("tone").GetString());
            var flashText = flash.RootElement.GetProperty("text").GetString();
            Assert.Contains("已生效", flashText, StringComparison.Ordinal);
            Assert.Contains("Paper", flashText, StringComparison.Ordinal);

            // 页面再打开一次：Paper 现在是「当前」，Ink 不再是
            var after = await site.GetAsync("/admin/themes", site.Admin, Ct);
            Assert.Contains("aria-label=\"自定义Paper\"", after.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("aria-label=\"自定义Ink\"", after.Body, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task 主题不存在时提示不动站点()
    {
        var dir = SetUpThemes();
        try
        {
            await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], dir, "ink", Ct);
            var response = await PostAsync(site, new Dictionary<string, string>(StringComparer.Ordinal) { ["action"] = "activate:nope" });
            Assert.Equal(StatusCodes.Status302Found, response.StatusCode);
            Assert.Contains(response.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal) && c.Contains("error", StringComparison.Ordinal));
            Assert.Equal("ink", site.Site.Shell.Descriptor.Theme);

            var previewNope = await PostAsync(site, new Dictionary<string, string>(StringComparer.Ordinal) { ["action"] = "preview:nope" });
            Assert.Contains(previewNope.Headers.SetCookie, static c => c!.Contains("np_flash=", StringComparison.Ordinal) && c.Contains("error", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>带防伪令牌提交主题动作：先以管理员身份 GET 主题页取令牌与 <c>np_csrf</c> cookie（令牌绑身份，跟具体表单无关）。</summary>
    private static async Task<TestResponse> PostAsync(AdminSite site, Dictionary<string, string> fields)
    {
        var page = await site.GetAsync("/admin/themes", site.Admin, Ct);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        Assert.NotEmpty(token);
        var cookie = CookiePair(page, "np_csrf");
        fields["__RequestVerificationToken"] = token;
        fields.TryAdd("returnUrl", "/admin/themes");
        return await site.FormAsync(
            ThemeActionEndpoints.ThemesPath,
            fields,
            site.Admin,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie },
            Ct);
    }

    private static string CookiePair(TestResponse response, string name) =>
        response.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(c => c.StartsWith(name + "=", StringComparison.Ordinal));

    private static string SetCookieLine(TestResponse response, string name) =>
        response.Headers.SetCookie.First(c => c!.StartsWith(name + "=", StringComparison.Ordinal))!;

    private static bool IsExpired(string setCookieHeader) =>
        setCookieHeader.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase) || setCookieHeader.Contains("max-age=0", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
