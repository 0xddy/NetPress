using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;

namespace NetPress.Admin.Tests;

/// <summary>插件列表页（35 P19）：标签页与计数、搜索、启停经动作端点重建站点运行时（长操作）、检查更新、自动更新、卸载的门槛与能力。</summary>
public sealed partial class PluginsTests
{
    private const string Path = "/admin/plugins";
    private const string AcmeId = "netpress.tests.acme-plugin";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 管理员看到插件列表标签页与搜索()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
        var page = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var html = page.Body;
        Assert.Contains("netpress.posts", html, StringComparison.Ordinal);
        Assert.Contains("acme", html, StringComparison.Ordinal);
        Assert.Contains("已启用", html, StringComparison.Ordinal);
        Assert.Contains("检查更新", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/plugins/add\"", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"disable:{AcmeId}\"", html, StringComparison.Ordinal);
        Assert.Contains("data-np-long=", html, StringComparison.Ordinal);
        Assert.Contains("value=\"bulk-enable\"", html, StringComparison.Ordinal);   // 批量操作
        // 视图链接（照 WordPress：「全部」总在，其余没有插件就不列）：全部 / 已启用 / 内置 有，没有已停用、开发目录、有更新、被暂停
        foreach (var label in new[] { "全部", "已启用", "内置" })
        {
            Assert.Contains(">" + label + "<span class=\"np-views__count\">", html, StringComparison.Ordinal);
        }

        foreach (var label in new[] { "已停用", "开发目录", "有更新", "被暂停" })
        {
            Assert.DoesNotContain(">" + label + "<span class=\"np-views__count\">", html, StringComparison.Ordinal);
        }

        var searched = await site.GetAsync(Path + "?q=acme", site.Admin, Ct);
        Assert.Contains("acme", searched.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"disable:netpress.posts\"", searched.Body, StringComparison.Ordinal);

        var disabledOnly = await site.GetAsync(Path + "?filter=disabled", site.Admin, Ct);
        Assert.Contains("没有匹配的插件", disabledOnly.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 停用再启用插件会重建站点运行时()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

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
    }

    [Fact]
    public async Task 检查更新自动更新与卸载的门槛()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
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
    }

    [Fact]
    public async Task 脚本动作回JSON不写闪存()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

        // 页面上挂好脚本要的东西：即时搜索、批量更新 / 删除、详情窗
        var page = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Contains("data-np-live-search", page.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"bulk-update\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"bulk-delete\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-plugin-modal", page.Body, StringComparison.Ordinal);
        Assert.Contains($"data-plugin=\"{AcmeId}\" data-name=", page.Body, StringComparison.Ordinal);

        // 自动更新：回 success 与现在的开关、读屏要播报的话，不写闪存
        var auto = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"auto-update:{AcmeId}"), ("enabled", "1"), ("ajax", "1"), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, auto.StatusCode);
        Assert.DoesNotContain(auto.Headers.SetCookie, static c => c!.StartsWith("np_flash=", StringComparison.Ordinal));
        using (var json = System.Text.Json.JsonDocument.Parse(auto.Body))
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
    public async Task 没有能力的人打不开也动不了()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync(Path, site.Editor, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status302Found, (await site.GetAsync(Path, null, Ct)).StatusCode);

        var (token, cookie) = await CsrfAsync(site, site.Editor, "/admin");
        var denied = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"disable:{AcmeId}"), ("returnUrl", Path), ("__RequestVerificationToken", token)), site.Editor, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie }, Ct);
        Assert.Equal(StatusCodes.Status302Found, denied.StatusCode);
        Assert.Equal("error", Flash(denied).Tone);
        await using var scope = site.Site.CreateScope();
        Assert.Contains(scope.ServiceProvider.GetRequiredService<ShellBuildContext>().Descriptor.Plugins, static p => p.Id == AcmeId);

        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"disable:{AcmeId}")), null, null, Ct)).StatusCode);
        var expired = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", $"disable:{AcmeId}"), ("returnUrl", Path), ("__RequestVerificationToken", "bad")), site.Admin, null, Ct);
        Assert.Equal("表单已过期，请重试。", Flash(expired).Text);
    }

    [Fact]
    public async Task 批量停用与启用合成一次重建()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };

        // 一项都没勾：不动
        var none = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", "bulk-disable"), ("returnUrl", Path), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal("error", Flash(none).Tone);

        var disabled = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", "bulk-disable"), ("ids", AcmeId), ("returnUrl", Path), ("__RequestVerificationToken", token)), site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, disabled.StatusCode);
        Assert.Equal("success", Flash(disabled).Tone);
        await using (var scope = site.Site.CreateScope())
        {
            Assert.DoesNotContain(scope.ServiceProvider.GetRequiredService<ShellBuildContext>().Descriptor.Plugins, static p => p.Id == AcmeId);
        }

        var (token2, cookie2) = await CsrfAsync(site, site.Admin);
        var enabled = await site.FormAsync(Endpoints.PluginActionEndpoints.PluginsPath, Fields(("action", "bulk-enable"), ("ids", AcmeId), ("ids", "netpress.posts"), ("returnUrl", Path), ("__RequestVerificationToken", token2)), site.Admin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie2 }, Ct);
        Assert.Equal("success", Flash(enabled).Tone);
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
