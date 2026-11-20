using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Modules.Posts;
using NetPress.Plugins.Redirection;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>真实后台九页使用插件翻译和请求语言，并遵守各自能力边界。</summary>
public sealed partial class RedirectionAdminTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 插件列表设置快捷入口遵守语言权限与启停状态()
    {
        var redirection = new TypePluginSource.Entry(typeof(RedirectionPlugin), Origin: PluginOrigin.Installed);
        var acme = new TypePluginSource.Entry(typeof(AcmePlugin), Origin: PluginOrigin.Bundled);
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), redirection, typeof(RedirectionAdminLocalePlugin), acme], Ct);
        const string settingsLink = "href=\"/admin/redirection/options\"";
        foreach (var locale in new[] { "zh-CN", "en-US" })
        {
            var admin = new ClaimsPrincipal(site.Admin);
            admin.AddIdentity(new ClaimsIdentity([new Claim(RedirectionAdminLocalePlugin.LocaleClaim, locale)]));
            var page = await site.GetAsync("/admin/plugins", admin, Ct);
            Assert.Equal(200, page.StatusCode);
            var row = PluginRow(page.Body, RedirectionIds.Plugin);
            Assert.Contains($"{settingsLink}>{(locale == "zh-CN" ? "设置" : "Settings")}</a>", row, StringComparison.Ordinal);
            Assert.True(row.IndexOf(settingsLink, StringComparison.Ordinal) < row.IndexOf("value=\"disable:", StringComparison.Ordinal));
            Assert.Equal(200, (await site.GetAsync("/admin/redirection/options", admin, Ct)).StatusCode);
            Assert.Contains("href=\"/admin/settings/acme\"", PluginRow(page.Body, "netpress.tests.acme-plugin"), StringComparison.Ordinal);
        }

        // 可以管理插件不等于可以访问插件设置；两种设置页都按目标能力隐藏入口。
        var manager = new ClaimsPrincipal(site.Admin);
        manager.AddIdentity(new ClaimsIdentity([new Claim(NetPressClaims.TokenScopes, Capabilities.SitePlugins)]));
        var limited = await site.GetAsync("/admin/plugins", manager, Ct);
        Assert.Equal(200, limited.StatusCode);
        Assert.DoesNotContain(settingsLink, PluginRow(limited.Body, RedirectionIds.Plugin), StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/admin/settings/acme\"", PluginRow(limited.Body, "netpress.tests.acme-plugin"), StringComparison.Ordinal);
        Assert.Equal(403, (await site.GetAsync("/admin/redirection/options", manager, Ct)).StatusCode);

        await using (var scope = site.Site.CreateScope())
            Assert.True((await scope.ServiceProvider.GetRequiredService<ShellChanges>().DisablePluginAsync(RedirectionIds.Plugin, false, Ct)).Succeeded);
        var disabled = await site.GetAsync("/admin/plugins", site.Admin, Ct);
        var disabledRow = PluginRow(disabled.Body, RedirectionIds.Plugin);
        Assert.DoesNotContain(settingsLink, disabledRow, StringComparison.Ordinal);
        Assert.Contains($"value=\"enable:{RedirectionIds.Plugin}\"", disabledRow, StringComparison.Ordinal);

        await using (var scope = site.Site.CreateScope())
            Assert.True((await scope.ServiceProvider.GetRequiredService<ShellChanges>().EnablePluginAsync(RedirectionIds.Plugin, Ct)).Succeeded);
        var enabled = await site.GetAsync("/admin/plugins", site.Admin, Ct);
        Assert.Contains(settingsLink, PluginRow(enabled.Body, RedirectionIds.Plugin), StringComparison.Ordinal);
    }

    private static string PluginRow(string html, string id)
    {
        var match = Regex.Match(html, "<tr[^>]*data-plugin=\"" + Regex.Escape(id) + "\"[^>]*>.*?</tr>", RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        Assert.True(match.Success, "插件列表缺少目标行");
        return match.Value;
    }

    [Fact]
    public async Task 九页中英标题权限与普通JS翻译使用请求语言()
    {
        var plugin = new TypePluginSource.Entry(typeof(RedirectionPlugin), Origin: PluginOrigin.Development);
        var probe = new TypePluginSource.Entry(typeof(RedirectionAdminLocalePlugin), Origin: PluginOrigin.Development);
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), plugin, probe], Ct);
        var probeId = TypePluginSource.Describe(probe).Id;
        var version = TypePluginSource.Describe(plugin).Version.ToNormalizedString();
        Directory.CreateDirectory(site.Site.LanguagesDirectory!);
        foreach (var (locale, js, jsx) in new[] { ("zh-CN", "普通脚本译文", "组件脚本译文"), ("en-US", "JavaScript translation", "JSX translation") })
        {
            await File.WriteAllTextAsync(Path.Combine(site.Site.LanguagesDirectory!, $"{probeId}-{locale}.po"), $$"""
                #: plugins/test/wwwroot/admin/probe.js:14
                msgid "Probe.JavaScript"
                msgstr "{{js}}"

                #: plugins/test/wwwroot/admin/probe.jsx:27
                msgid "Probe.Jsx"
                msgstr "{{jsx}}"

                #: plugins/test/ServerOnly.cs:8
                msgid "Probe.ServerOnly"
                msgstr "server only"
                """, Ct);
        }

        var pages = new[]
        {
            (Path: "", Chinese: "重定向", English: "Redirections"),
            (Path: "/groups", Chinese: "分组", English: "Groups"),
            (Path: "/site", Chinese: "站点", English: "Site"),
            (Path: "/log", Chinese: "重定向日志", English: "Redirect logs"),
            (Path: "/404s", Chinese: "404 日志", English: "404 logs"),
            (Path: "/import", Chinese: "导入", English: "Import"),
            (Path: "/export", Chinese: "导出", English: "Export"),
            (Path: "/options", Chinese: "选项", English: "Options"),
            (Path: "/support", Chinese: "支持", English: "Support"),
        };
        foreach (var locale in new[] { "zh-CN", "en-US" })
        {
            // 站点一直是中文；只有本次用户的界面语言改变，ctx.locale 不能取站点快照。
            var admin = new ClaimsPrincipal(site.Admin);
            admin.AddIdentity(new ClaimsIdentity([new Claim(RedirectionAdminLocalePlugin.LocaleClaim, locale)]));
            Assert.Equal("zh-CN", (await site.Site.Services.GetRequiredService<SiteStore>().LoadAsync(Ct))!.Locale);
            foreach (var page in pages)
            {
                var path = "/admin/redirection" + page.Path;
                var response = await site.GetAsync(path, admin, Ct);
                Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
                Assert.Contains($"<html lang=\"{locale}\"", response.Body, StringComparison.Ordinal);
                Assert.Contains("data-np-mount=\"module\"", response.Body, StringComparison.Ordinal);
                Assert.Contains($"data-np-module=\"/_plugins/{RedirectionIds.Plugin}/{version}/admin/redirection.js\"", response.Body, StringComparison.Ordinal);
                Assert.Contains($"data-np-style=\"/_plugins/{RedirectionIds.Plugin}/{version}/admin/redirection.css\"", response.Body, StringComparison.Ordinal);
                var context = ReadScript(response.Body, ContextPattern());
                Assert.Equal(locale, context.GetProperty("locale").GetString());
                Assert.Equal(RedirectionIds.Plugin, context.GetProperty("page").GetProperty("pluginId").GetString());
                Assert.Equal(path, context.GetProperty("page").GetProperty("url").GetString());
                Assert.Equal(locale == "zh-CN" ? page.Chinese : page.English, context.GetProperty("page").GetProperty("title").GetString());
                Assert.NotEmpty(context.GetProperty("csrf").GetProperty("token").GetString()!);
                var resources = ReadScript(response.Body, TranslationsPattern());
                Assert.Equal(locale, resources.GetProperty("locale").GetString());
                var domains = resources.GetProperty("domains");
                Assert.True(domains.TryGetProperty(RedirectionIds.Plugin, out var redirection), "插件域未送入真实后台页");
                Assert.NotEmpty(redirection.GetProperty("messages").EnumerateObject());
                var messages = domains.GetProperty(probeId).GetProperty("messages");
                Assert.Equal(locale == "zh-CN" ? "普通脚本译文" : "JavaScript translation", messages.GetProperty("Probe.JavaScript").GetString());
                Assert.Equal(locale == "zh-CN" ? "组件脚本译文" : "JSX translation", messages.GetProperty("Probe.Jsx").GetString());
                Assert.False(messages.TryGetProperty("Probe.ServerOnly", out _));
            }
        }

        foreach (var page in pages)
        {
            var denied = await site.GetAsync("/admin/redirection" + page.Path, site.Author, Ct);
            Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
            Assert.DoesNotContain("data-np-mount=\"module\"", denied.Body, StringComparison.Ordinal);
        }
        Assert.Equal(StatusCodes.Status404NotFound, (await site.GetAsync("/admin/redirection/nonexistent", site.Admin, Ct)).StatusCode);
    }

    private static JsonElement ReadScript(string html, Regex pattern)
    {
        var match = pattern.Match(html);
        Assert.True(match.Success, "后台页缺少 JSON 启动数据");
        using var document = JsonDocument.Parse(match.Groups[1].Value);
        return document.RootElement.Clone();
    }

    [GeneratedRegex("<script type=\"application/json\" data-np-ctx[^>]*>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex ContextPattern();

    [GeneratedRegex("<script type=\"application/json\" id=\"np-i18n\"[^>]*>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex TranslationsPattern();
}

/// <summary>通过公开语言钩子模拟用户界面偏好，站点语言保持原值。</summary>
public sealed class RedirectionAdminLocalePlugin : Plugin
{
    public const string LocaleClaim = "test:redirection-locale";

    public override void Configure(IShellBuilder shell) => shell.Hooks.Filter(LocalizationHooks.Locale,
        static (locale, args) => args.User?.FindFirst(LocaleClaim)?.Value ?? locale, id: "request-locale");
}
