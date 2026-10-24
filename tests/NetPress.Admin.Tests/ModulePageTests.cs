using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>
/// JS 应用页（19「JS 应用页」）：插件 <c>shell.Admin.Pages.Module</c> 登记地址、标题与模块，后台在那个地址渲染外壳、标题与一个挂载点，
/// 模块地址映射到 <c>/_plugins/{id}/{version}/…</c>；每个页面都带后台的 import map 与本次请求的脚本随机数，配了策略还发 CSP 头。
/// </summary>
public sealed partial class ModulePageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Acme 插件在当前 Shell 里的版本（合成清单给的 1.0.0，不写死）。</summary>
    private static string AcmeVersion => TypePluginSource.Describe(typeof(AcmePlugin)).Version.ToNormalizedString();

    [Fact]
    public async Task 插件登记的地址渲染出挂载点与ctx()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
        var page = await site.GetAsync("/admin/acme/board", site.Admin, Ct);

        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("<h1 class=\"np-h1\">看板</h1>", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-mount=\"module\"", page.Body, StringComparison.Ordinal);
        Assert.Contains($"data-np-module=\"/_plugins/netpress.tests.acme-plugin/{AcmeVersion}/admin/board.js\"", page.Body, StringComparison.Ordinal);
        Assert.Contains($"data-np-style=\"/_plugins/netpress.tests.acme-plugin/{AcmeVersion}/admin/board.css\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-enhance-nav=\"false\"", page.Body, StringComparison.Ordinal);

        // ctx：地址、标题、插件、当前用户、防伪头与 REST 基址
        var match = CtxPattern().Match(page.Body);
        Assert.True(match.Success, "挂载点里没有 ctx");
        var ctx = match.Groups["json"].Value;
        Assert.Contains("\"pluginId\":\"netpress.tests.acme-plugin\"", ctx, StringComparison.Ordinal);
        Assert.Contains("\"url\":\"/admin/acme/board\"", ctx, StringComparison.Ordinal);
        Assert.Contains("\"title\":\"看板\"", ctx, StringComparison.Ordinal);
        Assert.Contains("\"name\":\"admin显示名\"", ctx, StringComparison.Ordinal);
        Assert.Contains("\"header\":\"X-CSRF-Token\"", ctx, StringComparison.Ordinal);
        Assert.Contains("\"apiBase\":\"/api/v1\"", ctx, StringComparison.Ordinal);
        Assert.Contains("\"site:settings\"", ctx, StringComparison.Ordinal);
        // 嵌在 <script> 里不能提前闭合：'<' 一律写成 <
        Assert.DoesNotContain("<", ctx, StringComparison.Ordinal);
        Assert.NotEmpty(System.Text.Json.JsonDocument.Parse(ctx).RootElement.GetProperty("csrf").GetProperty("token").GetString()!);

        // 末尾斜杠也认得；没登记过的地址照旧 404
        Assert.Equal(StatusCodes.Status200OK, (await site.GetAsync("/admin/acme/board/", site.Admin, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/acme/nothing", site.Admin, Ct)).StatusCode);
    }

    [Fact]
    public async Task 没有登记的能力时整页403()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
        var page = await site.GetAsync("/admin/acme/board", site.Author, Ct);

        Assert.Equal(StatusCodes.Status403Forbidden, page.StatusCode);
        Assert.DoesNotContain("data-np-mount=\"module\"", page.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 每个后台页面都带import_map()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var dashboard = await site.GetAsync("/admin", site.Admin, Ct);

        Assert.Equal(StatusCodes.Status200OK, dashboard.StatusCode);
        Assert.Contains("<script type=\"importmap\" nonce=\"", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("\"react\":\"/_content/NetPress.Admin/editor/vendor/react.js?v=", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("\"@netpress/editor\"", dashboard.Body, StringComparison.Ordinal);

        // import map 必须排在模块脚本（以及启动 Blazor 的脚本）前面
        var map = dashboard.Body.IndexOf("type=\"importmap\"", StringComparison.Ordinal);
        var blazor = dashboard.Body.IndexOf("blazor.web.js", StringComparison.Ordinal);
        Assert.True(map >= 0 && blazor > map, "import map 没排在 blazor.web.js 前面");
    }

    [Fact]
    public async Task 配了策略时发CSP头且每个脚本都带同一个随机数()
    {
        const string Policy = "default-src 'self'; script-src 'self' 'nonce-{nonce}'; style-src 'self' 'unsafe-inline'; img-src * data:; object-src 'none'; base-uri 'self'";
        await using var site = await AdminSite.CreateAsync(
            [typeof(PostsPlugin), typeof(AcmePlugin)],
            static services => services.AddSingleton(new AdminOptions { ContentSecurityPolicy = Policy }),
            Ct);

        foreach (var path in new[] { "/admin", "/admin/login", "/admin/content/post", "/admin/acme/board" })
        {
            var page = await site.GetAsync(path, path == "/admin/login" ? null : site.Admin, Ct);
            var header = page.Headers.ContentSecurityPolicy.ToString();
            Assert.StartsWith("default-src 'self'; script-src 'self' 'nonce-", header, StringComparison.Ordinal);
            // 策略里没写 frame-ancestors：自动补上，不丢 Blazor 原本那层防嵌套
            Assert.EndsWith("; frame-ancestors 'self'", header, StringComparison.Ordinal);
            var nonce = NoncePattern().Match(header).Groups[1].Value;
            Assert.Equal(32, nonce.Length);

            var scripts = ScriptPattern().Matches(page.Body);
            Assert.NotEmpty(scripts);
            foreach (Match script in scripts)
            {
                Assert.Contains($"nonce=\"{nonce}\"", script.Value, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task 没配策略时不发头()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var dashboard = await site.GetAsync("/admin", site.Admin, Ct);

        // 只剩交互式 Blazor 自己那条防嵌套
        Assert.Equal("frame-ancestors 'self'", dashboard.Headers.ContentSecurityPolicy.ToString());
    }

    [GeneratedRegex("<script type=\"application/json\" data-np-ctx[^>]*>(?<json>.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex CtxPattern();

    [GeneratedRegex("'nonce-([0-9a-f]{32})'")]
    private static partial Regex NoncePattern();

    /// <summary>每一个 <c>&lt;script</c> 开标签（含属性）。</summary>
    [GeneratedRegex("<script[^>]*>")]
    private static partial Regex ScriptPattern();
}
