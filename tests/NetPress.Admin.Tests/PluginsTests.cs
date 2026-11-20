using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>插件列表页（35 P19），两条场景：标签页与计数、搜索 → 没有能力的人打不开也动不了 → 检查更新 / 自动更新 / 卸载的门槛 → 脚本动作回 JSON 不写闪存；
/// 停用再启用插件重建站点运行时（长操作）→ 批量停用与启用合成一次重建。</summary>
public sealed partial class PluginsTests
{
    private const string Path = "/admin/plugins";
    private const string AcmeId = "netpress.tests.acme-plugin";
    private const string AcmeRow = $"data-plugin=\"{AcmeId}\" data-name=";
    private const string PostsRow = "data-plugin=\"netpress.posts\" data-name=";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 列表能力门槛与脚本动作()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), new TypePluginSource.Entry(typeof(AcmePlugin), Origin: PluginOrigin.Bundled)], Ct);

        // —— 步骤：管理员看到插件列表、标签页与搜索 ——
        var page = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;
        Assert.DoesNotContain(PostsRow, html, StringComparison.Ordinal);
        Assert.Contains(AcmeRow, html, StringComparison.Ordinal);
        Assert.Contains("已启用", html, StringComparison.Ordinal);
        Assert.Contains("检查更新", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/plugins/add\"", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"disable:{AcmeId}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-long=", html, StringComparison.Ordinal);
        Assert.Contains("value=\"bulk-enable\"", html, StringComparison.Ordinal);   // 批量操作
        // 「全部」和「已启用」各统计一个随宿主分发的插件，「内置」单独统计文章模块。
        foreach (var label in new[] { "全部", "已启用", "内置" })
        {
            Assert.Contains($">{label}<span class=\"np-views__count\">（1）</span>", html, StringComparison.Ordinal);
        }

        foreach (var label in new[] { "已停用", "已安装", "开发目录", "有更新", "被暂停" })
        {
            Assert.DoesNotContain(">" + label + "<span class=\"np-views__count\">", html, StringComparison.Ordinal);
        }

        var enabledOnly = await site.GetAsync(Path + "?filter=enabled", site.Admin, Ct);
        Assert.Contains(AcmeRow, enabledOnly.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(PostsRow, enabledOnly.Body, StringComparison.Ordinal);

        var disabledOnly = await site.GetAsync(Path + "?filter=disabled", site.Admin, Ct);
        Assert.Contains("没有匹配的插件", disabledOnly.Body, StringComparison.Ordinal);

        Assert.Contains($"href=\"{Path}?filter=builtin\"", html, StringComparison.Ordinal);
        var builtInOnly = await site.GetAsync(Path + "?filter=builtin", site.Admin, Ct);
        Assert.Contains(PostsRow, builtInOnly.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(AcmeRow, builtInOnly.Body, StringComparison.Ordinal);

        // 搜索只查当前视图里的插件。
        var searched = await site.GetAsync(Path + "?q=acme", site.Admin, Ct);
        Assert.Contains(AcmeRow, searched.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(PostsRow, searched.Body, StringComparison.Ordinal);

        var searchedPosts = await site.GetAsync(Path + "?q=netpress.posts", site.Admin, Ct);
        Assert.Contains("没有匹配的插件", searchedPosts.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(PostsRow, searchedPosts.Body, StringComparison.Ordinal);

        var searchedBuiltIn = await site.GetAsync(Path + "?filter=builtin&q=netpress.posts", site.Admin, Ct);
        Assert.Contains(PostsRow, searchedBuiltIn.Body, StringComparison.Ordinal);

        var searchedAcmeInBuiltIn = await site.GetAsync(Path + "?filter=builtin&q=acme", site.Admin, Ct);
        Assert.Contains("没有匹配的插件", searchedAcmeInBuiltIn.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(AcmeRow, searchedAcmeInBuiltIn.Body, StringComparison.Ordinal);

        // 页面上挂好脚本要的东西：即时搜索、批量更新 / 删除、详情窗
        Assert.Contains("data-np-live-search", html, StringComparison.Ordinal);
        Assert.Contains("value=\"bulk-update\"", html, StringComparison.Ordinal);
        Assert.Contains("value=\"bulk-delete\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-plugin-modal", html, StringComparison.Ordinal);

        // —— 步骤：没有能力的人打不开也动不了 ——
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(Path, site.Editor, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status302Found, (await site.GetAsync(Path, null, Ct)).StatusCode);

        var (editorToken, editorCookie) = await CsrfAsync(site, site.Editor, "/admin");
        var denied = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"disable:{AcmeId}"), ("returnUrl", Path), ("__RequestVerificationToken", editorToken)), site.Editor, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = editorCookie }, Ct);
        Assert.Equal(StatusCodes.Status302Found, denied.StatusCode);
        Assert.Equal("error", Flash(denied).Tone);
        await using (var scope = site.Site.CreateScope())
        {
            Assert.Contains(scope.ServiceProvider.GetRequiredService<ShellBuildContext>().Descriptor.Plugins, static p => p.Id == AcmeId);
        }

        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"disable:{AcmeId}")), null, null, Ct)).StatusCode);
        var expiredForm = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"disable:{AcmeId}"), ("returnUrl", Path), ("__RequestVerificationToken", "bad")), site.Admin, null, Ct);
        Assert.Equal("表单已过期，请重试。", Flash(expiredForm).Text);

        // —— 步骤：检查更新、自动更新与卸载的门槛 ——
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

        var checkedUpdates = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", "check-updates"), ("returnUrl", Path), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, checkedUpdates.StatusCode);
        Assert.Equal("success", Flash(checkedUpdates).Tone);

        // 没启用过（没有激活记录）的插件设不了自动更新
        var auto = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"auto-update:{AcmeId}"), ("enabled", "1"), ("returnUrl", Path), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Contains("自动更新", Flash(auto).Text, StringComparison.Ordinal);

        // 卸载：没勾确认不卸；内置模块卸不掉
        var unconfirmed = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", "uninstall:netpress.posts"), ("returnUrl", Path), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal("请勾选确认。", Flash(unconfirmed).Text);
        var builtIn = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", "uninstall:netpress.posts"), ("confirm", "1"), ("returnUrl", Path), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal("error", Flash(builtIn).Tone);

        // 不认识的操作
        var unknown = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"explode:{AcmeId}"), ("returnUrl", Path), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal("不认识的操作。", Flash(unknown).Text);

        // —— 步骤：脚本动作回 JSON，不写闪存 ——
        // 自动更新：回 success 与现在的开关、读屏要播报的话，不写闪存
        var autoAjax = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"auto-update:{AcmeId}"), ("enabled", "1"), ("ajax", "1"), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, autoAjax.StatusCode);
        Assert.DoesNotContain(autoAjax.Headers.SetCookie, static c => c!.StartsWith("np_flash=", StringComparison.Ordinal));
        using (var json = System.Text.Json.JsonDocument.Parse(autoAjax.Body))
        {
            Assert.True(json.RootElement.GetProperty("success").GetBoolean());
            Assert.True(json.RootElement.GetProperty("autoUpdate").GetBoolean());
            Assert.Equal("自动更新已启用", json.RootElement.GetProperty("message").GetString());
            Assert.Equal(AcmeId, json.RootElement.GetProperty("plugin").GetString());
        }

        // 删除内置模块：没删成，回原因
        var uninstall = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", "uninstall:netpress.posts"), ("confirm", "1"), ("deleteData", "1"), ("ajax", "1"), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        using (var json = System.Text.Json.JsonDocument.Parse(uninstall.Body))
        {
            Assert.False(json.RootElement.GetProperty("success").GetBoolean());
            Assert.False(string.IsNullOrEmpty(json.RootElement.GetProperty("error").GetString()));
        }

        // 版本号写错的更新
        var update = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"update:{AcmeId}"), ("version", "x.y"), ("ajax", "1"), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        using (var json = System.Text.Json.JsonDocument.Parse(update.Body))
        {
            Assert.Equal("版本号不对：x.y。", json.RootElement.GetProperty("error").GetString());
        }

        // 令牌过期：400 + JSON
        var expired = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"auto-update:{AcmeId}"), ("ajax", "1"), ("__RequestVerificationToken", "bad")), site.Admin, null, Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, expired.StatusCode);
        using (var json = System.Text.Json.JsonDocument.Parse(expired.Body))
        {
            Assert.Equal("表单已过期，请重试。", json.RootElement.GetProperty("error").GetString());
        }

        // 批量更新与删除（没有脚本时的退路）：一项都没勾就不动
        var none = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", "bulk-update"), ("returnUrl", Path), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal("error", Flash(none).Tone);
        var builtInDelete = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", "bulk-delete"), ("ids", "netpress.posts"), ("returnUrl", Path), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal("error", Flash(builtInDelete).Tone);
        Assert.Contains("没有删除", Flash(builtInDelete).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 停用启用与批量操作重建站点运行时()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), new TypePluginSource.Entry(typeof(AcmePlugin), Origin: PluginOrigin.Bundled)], Ct);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

        // —— 步骤：停用再启用插件会重建站点运行时 ——
        var disabled = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"disable:{AcmeId}"), ("returnUrl", Path), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, disabled.StatusCode);
        var flash = Flash(disabled);
        Assert.Equal("success", flash.Tone);
        Assert.StartsWith("已生效，描述版本 ", flash.Text, StringComparison.Ordinal);
        await using (var scope = site.Site.CreateScope())
        {
            Assert.DoesNotContain(scope.ServiceProvider.GetRequiredService<ShellBuildContext>().Descriptor.Plugins, static p => p.Id == AcmeId);
        }

        var list = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Contains($"value=\"enable:{AcmeId}\"", list.Body, StringComparison.Ordinal);
        Assert.Contains("已停用<span class=\"np-views__count\">（1）</span>", list.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("已启用<span class=\"np-views__count\">", list.Body, StringComparison.Ordinal);
        var disabledOnly = await site.GetAsync(Path + "?filter=disabled", site.Admin, Ct);
        Assert.Contains(AcmeRow, disabledOnly.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(PostsRow, disabledOnly.Body, StringComparison.Ordinal);

        // 新 Shell 换了防伪密钥？没有——数据保护是宿主级的，旧令牌继续可用
        var (token2, cookie2) = await CsrfAsync(site, site.Admin);
        var enabled = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"enable:{AcmeId}"), ("returnUrl", Path), ("__RequestVerificationToken", token2)), site.Admin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie2 }, Ct);
        Assert.Equal(StatusCodes.Status302Found, enabled.StatusCode);
        Assert.Equal("success", Flash(enabled).Tone);
        await using (var scope = site.Site.CreateScope())
        {
            Assert.Contains(scope.ServiceProvider.GetRequiredService<ShellBuildContext>().Descriptor.Plugins, static p => p.Id == AcmeId);
        }

        // 再启用一次：没有变化
        var (token3, cookie3) = await CsrfAsync(site, site.Admin);
        var again = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"enable:{AcmeId}"), ("returnUrl", Path), ("__RequestVerificationToken", token3)), site.Admin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie3 }, Ct);
        Assert.Equal("没有变化。", Flash(again).Text);

        // —— 步骤：批量停用与启用合成一次重建 ——
        var (bulkToken, bulkCookie) = await CsrfAsync(site, site.Admin);
        var bulkHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = bulkCookie };

        // 一项都没勾：不动
        var none = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", "bulk-disable"), ("returnUrl", Path), ("__RequestVerificationToken", bulkToken)), site.Admin, bulkHeaders, Ct);
        Assert.Equal("error", Flash(none).Tone);

        var bulkDisabled = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", "bulk-disable"), ("ids", AcmeId), ("returnUrl", Path), ("__RequestVerificationToken", bulkToken)), site.Admin, bulkHeaders, Ct);
        Assert.Equal(StatusCodes.Status302Found, bulkDisabled.StatusCode);
        Assert.Equal("success", Flash(bulkDisabled).Tone);
        await using (var scope = site.Site.CreateScope())
        {
            Assert.DoesNotContain(scope.ServiceProvider.GetRequiredService<ShellBuildContext>().Descriptor.Plugins, static p => p.Id == AcmeId);
        }

        var (token4, cookie4) = await CsrfAsync(site, site.Admin);
        var bulkEnabled = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", "bulk-enable"), ("ids", AcmeId), ("ids", "netpress.posts"), ("returnUrl", Path), ("__RequestVerificationToken", token4)), site.Admin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie4 }, Ct);
        Assert.Equal("success", Flash(bulkEnabled).Tone);
        await using (var scope = site.Site.CreateScope())
        {
            Assert.Contains(scope.ServiceProvider.GetRequiredService<ShellBuildContext>().Descriptor.Plugins, static p => p.Id == AcmeId);
        }
    }

    private static async Task<(string Token, string Cookie)> CsrfAsync(AdminSite site, System.Security.Claims.ClaimsPrincipal user, string path = Path)
    {
        var page = await site.GetAsync(path, user, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        return (token, cookie);
    }

    private static (string Tone, string Text) Flash(Testing.TestResponse response)
    {
        var cookie = response.Headers.SetCookie.Select(static c => c!).FirstOrDefault(static c => c.StartsWith("np_flash=", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        var json = Uri.UnescapeDataString(cookie.Split(';')[0]["np_flash=".Length..]);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("tone").GetString()!, document.RootElement.GetProperty("text").GetString()!);
    }

    private static List<KeyValuePair<string, string>> Fields(params (string Name, string Value)[] fields) =>
        [.. fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value))];

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
