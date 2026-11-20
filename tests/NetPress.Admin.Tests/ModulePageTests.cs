using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>
/// JS 应用页（19「JS 应用页」），两条场景：插件 <c>shell.Admin.Pages.Module</c> 登记的地址渲染出外壳、标题与挂载点（模块地址映射到 <c>/_plugins/{id}/{version}/…</c>）
/// → 没有登记的能力时整页 403 → 每个后台页面都带 import map → 没配策略时不发 CSP 头；配了策略时发 CSP 头且每个脚本都带同一个随机数。
/// </summary>
public sealed partial class ModulePageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Acme 插件在当前 Shell 里的版本（合成清单给的 1.0.0，不写死）。</summary>
    private static string AcmeVersion => TypePluginSource.Describe(typeof(AcmePlugin)).Version.ToNormalizedString();

    [Fact]
    public async Task 设置分组按用户权限显示菜单与标签且只加载当前模块()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(GroupedSettingsTestPlugin)], Ct);
        var root = AdminSettingsGroups.CacheConnections.Url;
        var dashboard = await site.GetAsync("/admin", site.Admin, Ct);
        Assert.Contains($"href=\"{root}\"", dashboard.Body, StringComparison.Ordinal);
        var both = await site.GetAsync(root + "/b", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, both.StatusCode);
        Assert.Contains("缓存连接", both.Body, StringComparison.Ordinal);
        Assert.Contains("role=\"tablist\"", both.Body, StringComparison.Ordinal);
        Assert.Contains($"href=\"{root}/a\"", both.Body, StringComparison.Ordinal);
        Assert.Contains("/provider-b.js\"", both.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("/provider-a.js\"", both.Body, StringComparison.Ordinal);
        Assert.Single(CtxPattern().Matches(both.Body));

        var only = await site.GetAsync(root, site.Author, Ct);
        Assert.Equal(StatusCodes.Status200OK, only.StatusCode);
        Assert.Contains($"href=\"{root}\"", only.Body, StringComparison.Ordinal);
        Assert.Contains("/provider-a.js\"", only.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("role=\"tablist\"", only.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("provider-b", only.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/admin/settings/reading\"", only.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(root + "/b", site.Author, Ct)).StatusCode);
        var denied = await site.GetAsync(root, site.Subscriber, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
        Assert.DoesNotContain("data-np-mount=\"module\"", denied.Body, StringComparison.Ordinal);
        Assert.DoesNotContain($"href=\"{root}\"", denied.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 挂载点能力import_map与缺省不发CSP()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);

        // —— 步骤：插件登记的地址渲染出挂载点与 ctx ——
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

        // —— 步骤：没有登记的能力时整页 403 ——
        var denied = await site.GetAsync("/admin/acme/board", site.Author, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
        Assert.DoesNotContain("data-np-mount=\"module\"", denied.Body, StringComparison.Ordinal);

        // —— 步骤：每个后台页面都带 import map ——
        var dashboard = await site.GetAsync("/admin", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, dashboard.StatusCode);
        Assert.Contains("<script type=\"importmap\" nonce=\"", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("\"react\":\"/_content/NetPress.Admin/editor/vendor/react.js?v=", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("\"@netpress/editor\"", dashboard.Body, StringComparison.Ordinal);

        // import map 必须排在模块脚本（以及启动 Blazor 的脚本）前面
        var map = dashboard.Body.IndexOf("type=\"importmap\"", StringComparison.Ordinal);
        var blazor = dashboard.Body.IndexOf("blazor.web.js", StringComparison.Ordinal);
        Assert.True(map >= 0 && blazor > map, "import map 没排在 blazor.web.js 前面");

        // —— 步骤：没配策略时不发头 ——
        // 只剩交互式 Blazor 自己那条防嵌套
        Assert.Equal("frame-ancestors 'self'", dashboard.Headers.ContentSecurityPolicy.ToString());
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

    [GeneratedRegex("<script type=\"application/json\" data-np-ctx[^>]*>(?<json>.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex CtxPattern();

    [GeneratedRegex("'nonce-([0-9a-f]{32})'")]
    private static partial Regex NoncePattern();

    /// <summary>每一个 <c>&lt;script</c> 开标签（含属性）。</summary>
    [GeneratedRegex("<script[^>]*>")]
    private static partial Regex ScriptPattern();
}

/// <summary>给站点管理员及内容作者分授两页，验证分组独立于具体适配器。</summary>
public sealed class GroupedSettingsTestPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        var group = AdminSettingsGroups.CacheConnections;
        shell.Admin.Pages.Module(new AdminModulePage { Url = group.Url + "/a", Title = "A", Module = "provider-a.js", Capabilities = [NetPress.Users.Capabilities.Content("post", NetPress.Users.Capabilities.Edit)], SettingsGroup = group });
        shell.Admin.Pages.Module(new AdminModulePage { Url = group.Url + "/b", Title = "B", Module = "provider-b.js", Capabilities = [NetPress.Users.Capabilities.SiteSettings], SettingsGroup = group });
    }
}
