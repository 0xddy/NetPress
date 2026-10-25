using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Settings;

namespace NetPress.Admin.Tests;

/// <summary>声明式设置页（35 P23）：模块 / 插件用 <c>shell.Admin.Settings.Add</c> 声明，后台按字段编辑器注册表渲染 <c>/admin/settings/{key}</c>，值存通用设置存储；菜单「设置」下自动多出子项。</summary>
public sealed partial class SettingsPageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 模块声明的设置页按字段渲染并出现在菜单里()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin)], Ct);
        var page = await site.GetAsync("/admin/settings/netpress.seo", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("搜索引擎", page.Body, StringComparison.Ordinal);
        Assert.Contains("分享卡片、结构化数据与收录规则。", page.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"field.twitterSite\"", page.Body, StringComparison.Ordinal);
        // 没存过时显示声明的缺省值：openGraph 勾上
        Assert.Matches("name=\"field.openGraph\"[^>]*checked", page.Body);
        Assert.DoesNotMatch("name=\"field.noIndexPaged\"[^>]*checked", page.Body);
        Assert.Contains("name=\"_handler\" value=\"settings\"", page.Body, StringComparison.Ordinal);

        // 菜单：「设置」下多出「搜索引擎」
        var dashboard = await site.GetAsync("/admin", site.Admin, Ct);
        Assert.Contains("href=\"/admin/settings/netpress.seo\"", dashboard.Body, StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/settings/nope", site.Admin, Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await site.GetAsync("/admin/settings/netpress.seo", site.Author, Ct)).StatusCode);
    }

    [Fact]
    public async Task 保存后模块读到新值且没声明的属性保留()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin)], Ct);
        await using (var scope = site.Site.CreateScope())
        {
            // 模块自己存过一行，带一个页面没声明的属性
            using var document = System.Text.Json.JsonDocument.Parse("{\"twitterSite\":\"@old\",\"extra\":\"keep\"}");
            await scope.ServiceProvider.GetRequiredService<ISettingStore>().SaveAsync(SeoSettings.Key, document.RootElement.Clone(), null, Ct);
        }

        var (fields, headers) = await FormAsync(site, "/admin/settings/netpress.seo", site.Admin, ("field.twitterSite", "@netpress"), ("field.structuredData", "true"), ("field.noIndexPaged", "true"), ("field.defaultImage", "/media/cover.webp"));
        var saved = await site.FormAsync("/admin/settings/netpress.seo", fields, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status302Found, saved.StatusCode);
        // 照 WordPress：回到 ?settings-updated=true，标题下出「设置已保存。」（不写闪存）
        Assert.EndsWith("/admin/settings/netpress.seo?settings-updated=true", saved.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(saved.Headers.SetCookie, static c => c!.StartsWith("np_flash=", StringComparison.Ordinal));
        var notice = await site.GetAsync("/admin/settings/netpress.seo?settings-updated=true", site.Admin, Ct);
        Assert.Contains("设置已保存。", notice.Body, StringComparison.Ordinal);
        Assert.Contains("data-np-canonical=\"/admin/settings/netpress.seo\"", notice.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-np-confirm-leave", notice.Body, StringComparison.Ordinal);

        await using (var scope = site.Site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ISettingStore>();
            var stored = await store.GetAsync(SeoSettings.Key, Ct);
            var settings = stored!.Value.Deserialize<SeoSettings>(JsonSerializerOptions.Web);
            Assert.NotNull(settings);
            Assert.Equal("@netpress", settings.TwitterSite);
            Assert.Equal("/media/cover.webp", settings.DefaultImage);
            Assert.True(settings.StructuredData);
            Assert.True(settings.NoIndexPaged);
            Assert.False(settings.OpenGraph);   // 没勾 = 假
            var raw = await store.GetAsync(SeoSettings.Key, Ct);
            Assert.Equal("keep", raw!.Value.GetProperty("extra").GetString());
        }

        var again = await site.GetAsync("/admin/settings/netpress.seo", site.Admin, Ct);
        Assert.Contains("value=\"@netpress\"", again.Body, StringComparison.Ordinal);
        Assert.DoesNotMatch("name=\"field.openGraph\"[^>]*checked", again.Body);
    }

    [Fact]
    public async Task 必填没填与整数填错时逐字段报错并保留已填的值()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], Ct);
        var page = await site.GetAsync("/admin/settings/acme", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("<h1 class=\"np-h1\">Acme</h1>", page.Body, StringComparison.Ordinal);
        Assert.Contains("Acme 日历的接入设置。", page.Body, StringComparison.Ordinal);

        var (fields, headers) = await FormAsync(site, "/admin/settings/acme", site.Admin, ("field.apiKey", ""), ("field.limit", "abc"), ("field.note", "留着的备注"));
        var rejected = await site.FormAsync("/admin/settings/acme", fields, site.Admin, headers, Ct);
        Assert.Equal(StatusCodes.Status200OK, rejected.StatusCode);
        Assert.Contains("「API 密钥」必填。", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("「上限」要填整数。", rejected.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"留着的备注\"", rejected.Body, StringComparison.Ordinal);

        await using var scope = site.Site.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<ISettingStore>().GetAsync("acme", Ct));
    }

    private static async Task<(List<KeyValuePair<string, string>> Fields, Dictionary<string, string> Headers)> FormAsync(AdminSite site, string path, System.Security.Claims.ClaimsPrincipal user, params (string Name, string Value)[] fields)
    {
        var page = await site.GetAsync(path, user, Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        var token = TokenPattern().Match(page.Body).Groups[1].Value;
        var handler = HandlerPattern().Match(page.Body).Groups[1].Value;
        var cookie = page.Headers.SetCookie.Select(static c => c!.Split(';')[0]).First(static c => c.StartsWith("np_csrf=", StringComparison.Ordinal));
        var list = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", token), new("_handler", handler) };
        list.AddRange(fields.Select(static f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return (list, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Cookie"] = cookie });
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("name=\"_handler\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex HandlerPattern();
}
