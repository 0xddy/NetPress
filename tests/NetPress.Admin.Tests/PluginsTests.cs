using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;
using NuGet.Versioning;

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

    [Fact]
    public async Task 应用市场浏览详情认领与恢复随附闭环()
    {
        var marketplace = new StubMarketplaceInstaller(AcmeId);
        var updater = new StubMarketplaceUpdater(AcmeId);
        await using var site = await AdminSite.CreateAsync(
            [typeof(PostsPlugin), new TypePluginSource.Entry(typeof(AcmePlugin), Origin: PluginOrigin.Bundled)],
            services =>
            {
                services.Configure<PluginOptions>(options =>
                {
                    options.AllowRuntimeInstall = true;
                    options.EnableOfficialMarketplace = false;
                    options.Sources.Clear();
                    options.Sources.Add(new PluginSourceOptions
                    {
                        Name = "official",
                        Type = PluginSourceTypes.Marketplace,
                        Url = "https://marketplace.example.test/v1/index.json",
                    });
                });
                services.Replace(ServiceDescriptor.Singleton<IPluginInstaller>(marketplace));
                services.Replace(ServiceDescriptor.Singleton<IPluginUpdater>(updater));
            },
            Ct);

        // —— 步骤 1：tab=upload 不触发默认市场浏览 ——
        var uploadTab = await site.GetAsync("/admin/plugins/add?tab=upload", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, uploadTab.StatusCode);
        Assert.Equal(0, marketplace.SearchCalls);

        // —— 步骤 2：默认浏览 /admin/plugins/add 展示分类、卡片元信息，且已启用的随附插件不提供「立即安装」 ——
        var addPage = await site.GetAsync("/admin/plugins/add", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, addPage.StatusCode);
        Assert.Equal(1, marketplace.SearchCalls);
        Assert.Contains("SEO 与分发", addPage.Body, StringComparison.Ordinal);
        Assert.Contains("官方认证", addPage.Body, StringComparison.Ordinal);
        Assert.Contains("精选", addPage.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-plugin-install=\"netpress.plugins.seotools\"", addPage.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-version=\"1.2.0\"", addPage.Body, StringComparison.Ordinal);
        Assert.Contains($"data-np-sha256=\"{StubMarketplaceInstaller.SeoSha256}\"", addPage.Body, StringComparison.Ordinal);
        Assert.Contains("/admin/plugins/marketplace/official/netpress.plugins.seotools?version=1.2.0", addPage.Body, StringComparison.Ordinal);
        // Acme 已随附启用：不能暴露绕过更新器的「立即安装」，有更新时直接提供「马上更新」就地更新按钮
        Assert.DoesNotContain($"data-np-plugin-install=\"{AcmeId}\"", addPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("pg-card__id", addPage.Body, StringComparison.Ordinal);
        Assert.Contains($"data-np-plugin-card-update=\"{AcmeId}\"", addPage.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"update:{AcmeId}\"", addPage.Body, StringComparison.Ordinal);
        Assert.Contains("马上更新", addPage.Body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/plugins/{AcmeId}\"", addPage.Body, StringComparison.Ordinal);

        // —— 步骤 3：分类筛选透传 source/category，且 ?install= 对话框绑定真实包源与 SHA-256 ——
        var filtered = await site.GetAsync("/admin/plugins/add?tab=source&source=official&category=seo", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, filtered.StatusCode);
        Assert.Equal("official", marketplace.LastSource);
        Assert.Equal("seo", marketplace.LastCategory);

        var confirmDialog = await site.GetAsync($"/admin/plugins/add?tab=source&install=netpress.plugins.seotools&pkgSource=official&version=1.2.0&sha256={StubMarketplaceInstaller.SeoSha256}", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, confirmDialog.StatusCode);
        Assert.Contains("name=\"source\" value=\"official\"", confirmDialog.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"{StubMarketplaceInstaller.SeoSha256}\"", confirmDialog.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-install-upload-enable\"", confirmDialog.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-install-upload-audit\"", confirmDialog.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-install-upload-force\"", confirmDialog.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-install-source-enable\"", confirmDialog.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-install-source-audit\"", confirmDialog.Body, StringComparison.Ordinal);
        Assert.Contains("id=\"np-install-source-force\"", confirmDialog.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"enable\"", confirmDialog.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"audit\"", confirmDialog.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"force\"", confirmDialog.Body, StringComparison.Ordinal);
        var domIds = IdPattern().Matches(confirmDialog.Body).Select(static m => m.Groups[1].Value).ToList();
        Assert.Empty(domIds.GroupBy(static id => id, StringComparer.Ordinal).Where(static g => g.Count() > 1).Select(static g => g.Key));

        // —— 步骤 4：未安装插件的市场详情路由返回 200 且含厚窗标记；原 /admin/plugins/{id} 维持 404 ——
        var marketDetail = await site.GetAsync("/admin/plugins/marketplace/official/netpress.plugins.seotools", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, marketDetail.StatusCode);
        Assert.Contains("data-np-modal-content", marketDetail.Body, StringComparison.Ordinal);
        Assert.Contains("更新日志", marketDetail.Body, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", marketDetail.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)</script>", marketDetail.Body, StringComparison.Ordinal);
        Assert.Contains("https://example.test/seotools", marketDetail.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript:", marketDetail.Body, StringComparison.OrdinalIgnoreCase);

        var missingInstalledDetail = await site.GetAsync("/admin/plugins/netpress.plugins.seotools", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status404NotFound, missingInstalledDetail.StatusCode);
        var missingMarketDetail = await site.GetAsync("/admin/plugins/marketplace/official/netpress.plugins.unknown", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status404NotFound, missingMarketDetail.StatusCode);

        // —— 步骤 5：插件列表/详情展示不兼容提示与恢复随附动作（不再展示打扰性的「尚未绑定插件源」横幅） ——
        var listPage = await site.GetAsync(Path, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, listPage.StatusCode);
        Assert.Contains("需要 NetPress &gt;=2.0.0", listPage.Body, StringComparison.Ordinal);
        Assert.Contains($"value=\"restore-bundled:{AcmeId}\"", listPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("尚未绑定插件源", listPage.Body, StringComparison.Ordinal);

        var detailPage = await site.GetAsync($"/admin/plugins/{AcmeId}?section=versions", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, detailPage.StatusCode);
        Assert.Contains("恢复随附版本", detailPage.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("尚未绑定插件源", detailPage.Body, StringComparison.Ordinal);

        var (token, cookie) = await CsrfAsync(site, site.Admin);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie };
        var claimed = await site.FormAsync(
            Endpoints.PluginActionEndpoints.PluginsPath,
            Fields(("action", $"claim-source:{AcmeId}"), ("source", "official"), ("ajax", "1"), ("__RequestVerificationToken", token)),
            site.Admin,
            headers,
            Ct);
        Assert.Equal(StatusCodes.Status200OK, claimed.StatusCode);
        Assert.Equal((AcmeId, "official"), marketplace.LastClaim);

        var updated = await site.FormAsync(
            Endpoints.PluginActionEndpoints.PluginsPath,
            Fields(("action", $"update:{AcmeId}"), ("version", "2.0.0"), ("ajax", "1"), ("__RequestVerificationToken", token)),
            site.Admin,
            headers,
            Ct);
        Assert.Equal(StatusCodes.Status200OK, updated.StatusCode);
        Assert.Equal((AcmeId, "2.0.0"), updater.LastUpdated);

        var restored = await site.FormAsync(
            Endpoints.PluginActionEndpoints.PluginsPath,
            Fields(("action", $"restore-bundled:{AcmeId}"), ("ajax", "1"), ("__RequestVerificationToken", token)),
            site.Admin,
            headers,
            Ct);
        Assert.Equal(StatusCodes.Status200OK, restored.StatusCode);
        Assert.Equal(AcmeId, updater.LastRestoredBundledId);

        // —— 步骤 6：REST API 搜索、更新不兼容提示、恢复随附与认领源 ——
        var restSearch = await site.GetAsync("/api/v1/admin/plugins/search?source=official&category=seo", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, restSearch.StatusCode);
        using (var doc = System.Text.Json.JsonDocument.Parse(restSearch.Body))
        {
            var first = doc.RootElement[0];
            Assert.Equal("netpress.plugins.seotools", first.GetProperty("id").GetString());
            Assert.Equal("seo", first.GetProperty("category").GetString());
            Assert.True(first.GetProperty("verified").GetBoolean());
            Assert.True(first.GetProperty("featured").GetBoolean());
            Assert.Equal(StubMarketplaceInstaller.SeoSha256, first.GetProperty("sha256").GetString());
        }

        var restUpdates = await site.GetAsync("/api/v1/admin/plugins/updates", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, restUpdates.StatusCode);
        using (var doc = System.Text.Json.JsonDocument.Parse(restUpdates.Body))
        {
            Assert.Equal("2.0.0", doc.RootElement.GetProperty("incompatible")[0].GetProperty("latest").GetString());
            Assert.True(doc.RootElement.TryGetProperty("lastCheckedAt", out _));
        }

        var restClaim = await site.Site.SendAsync(new Testing.TestRequest($"/api/v1/admin/plugins/{AcmeId}/claim-source")
        {
            Method = HttpMethods.Post,
            User = site.Admin,
            ContentType = "application/json",
            Body = "{\"source\":\"official\"}",
        }, Ct);
        Assert.Equal(StatusCodes.Status200OK, restClaim.StatusCode);

        var restRestore = await site.Site.SendAsync(new Testing.TestRequest($"/api/v1/admin/plugins/{AcmeId}/restore-bundled")
        {
            Method = HttpMethods.Post,
            User = site.Admin,
        }, Ct);
        Assert.Equal(StatusCodes.Status200OK, restRestore.StatusCode);
    }

    private sealed class StubMarketplaceInstaller(string acmeId) : IPluginInstaller
    {
        public const string SeoSha256 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        public int SearchCalls { get; private set; }
        public string? LastSource { get; private set; }
        public string? LastCategory { get; private set; }
        public (string Id, string Source)? LastClaim { get; private set; }

        public bool HasBrowseableSources(string? source = null) =>
            string.IsNullOrEmpty(source) || string.Equals(source, "official", StringComparison.OrdinalIgnoreCase);

        public Task<IReadOnlyList<MarketplaceCategoryInfo>> GetCategoriesAsync(string? source = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MarketplaceCategoryInfo>>([new("seo", "SEO 与分发", "SEO")]);

        public Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take = 20, CancellationToken cancellationToken = default) =>
            SearchAsync(query, take, null, null, cancellationToken);

        public Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take, string? source, string? category = null, CancellationToken cancellationToken = default)
        {
            SearchCalls++;
            LastSource = source;
            LastCategory = category;
            var seo = new PluginPackageInfo("netpress.plugins.seotools", "1.2.0", "SEO 工具", "站点 SEO 增强", "NetPress", "official")
            {
                Kind = "plugin",
                Category = "seo",
                Tags = ["seo", "sitemap"],
                Verified = true,
                Featured = true,
                HostCompatible = true,
                Sha256 = SeoSha256,
                Size = 12345,
            };
            var acme = new PluginPackageInfo(acmeId, "2.0.0", "Acme 插件", "随附插件的新版本", "NetPress", "official")
            {
                Kind = "plugin",
                Category = "tools",
                Verified = true,
                HostCompatible = true,
            };

            IReadOnlyList<PluginPackageInfo> all = [seo, acme];
            if (!string.IsNullOrWhiteSpace(category))
            {
                all = [.. all.Where(p => string.Equals(p.Category, category, StringComparison.OrdinalIgnoreCase))];
            }

            return Task.FromResult(all);
        }

        public Task<MarketplacePluginDetail?> GetMarketplaceDetailAsync(string source, string packageId, CancellationToken cancellationToken = default)
        {
            if (!string.Equals(source, "official", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(packageId, "netpress.plugins.seotools", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<MarketplacePluginDetail?>(null);
            }

            return Task.FromResult<MarketplacePluginDetail?>(new MarketplacePluginDetail
            {
                Source = "official",
                Id = "netpress.plugins.seotools",
                Kind = "plugin",
                Name = "SEO 工具",
                Description = "站点 SEO 增强",
                Authors = ["NetPress"],
                License = "MIT",
                Homepage = "https://example.test/seotools",
                Repository = "javascript:alert(1)",
                Category = "seo",
                Tags = ["seo"],
                Verified = true,
                Featured = true,
                Versions =
                [
                    new MarketplacePluginVersionInfo
                    {
                        Version = "1.2.0",
                        RequiresNetPress = ">=0.1.0",
                        HostCompatible = true,
                        DownloadUrl = "https://example.test/seotools.1.2.0.nupkg",
                        Sha256 = SeoSha256,
                        Size = 12345,
                        ReleaseNotes = "修复问题 <script>alert(1)</script>",
                        Permissions = ["sdk:hooks"],
                    },
                ],
            });
        }

        public IReadOnlyList<InstalledPackageInfo> Installed() =>
        [
            new InstalledPackageInfo
            {
                Id = acmeId,
                Version = "1.0.0",
                Sha256 = SeoSha256,
                InstalledAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
                Source = "upload",
            },
        ];

        public Task<PluginClaimSourceResult> ClaimSourceAsync(string pluginId, string sourceName, CancellationToken cancellationToken = default)
        {
            LastClaim = (pluginId, sourceName);
            return Task.FromResult(new PluginClaimSourceResult(true, null, sourceName, "claimed"));
        }

        public Task<PluginInstallResult> InstallAsync(Stream package, PluginInstallOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PluginInstallResult> InstallAsync(string packageId, string? version = null, PluginInstallOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PluginInstallResult> InstallFromUrlAsync(Uri url, PluginInstallOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PluginUninstallResult> UninstallAsync(string pluginId, SemanticVersion? version = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PluginUninstallResult> UninstallAsync(string pluginId, SemanticVersion? version, bool deleteData, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<PluginPackageInfo>> VersionsAsync(string packageId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PluginPackageInfo>>([]);

        public Task<IReadOnlyList<string>> SyncAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class StubMarketplaceUpdater(string acmeId) : IPluginUpdater
    {
        public string? LastRestoredBundledId { get; private set; }
        public (string Id, string? Version)? LastUpdated { get; private set; }

        public IReadOnlyList<PluginUpdateInfo> Available => [];

        public IReadOnlyList<PluginIncompatibleUpdateInfo> Incompatible =>
        [
            new(acmeId, new SemanticVersion(1, 0, 0), new SemanticVersion(2, 0, 0), ">=2.0.0", "official", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)),
        ];

        public DateTimeOffset? LastCheckedAt => new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        public IReadOnlyList<PluginUpdateObservation> Observations => [];

        public Task<IReadOnlyList<PluginUpdateInfo>> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PluginUpdateInfo>>([]);

        public Task<PluginUpdateResult> UpdateAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default)
        {
            LastUpdated = (pluginId, version);
            return Task.FromResult(new PluginUpdateResult(true, null, new SemanticVersion(1, 0, 0), new SemanticVersion(2, 0, 0), "updated"));
        }

        public Task<PluginUpdateResult> RollbackAsync(string pluginId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PluginUpdateResult(false, "unsupported"));

        public Task<PluginUpdateResult> RestoreBundledAsync(string pluginId, CancellationToken cancellationToken = default)
        {
            LastRestoredBundledId = pluginId;
            return Task.FromResult(new PluginUpdateResult(true, null, new SemanticVersion(1, 0, 1), new SemanticVersion(1, 0, 0), "restored-bundled"));
        }

        public Task<bool> SetAutoUpdateAsync(string pluginId, bool enabled, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public PluginUpdateObservation? FindObservation(string pluginId) => null;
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

    [GeneratedRegex("\\bid=\"([^\"]+)\"")]
    private static partial Regex IdPattern();
}
