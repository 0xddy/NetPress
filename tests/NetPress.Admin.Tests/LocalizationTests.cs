using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Services;
using NetPress.Data;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Modules.Posts;
using NetPress.Samples.Events;
using NetPress.Theming;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>站点语言（42 第 6 周）：一个站点先中文后英文——切换站点语言之后，后台整页与前台核心模板都换成英文，`&lt;html lang&gt;` 跟着变。</summary>
public sealed partial class LocalizationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 切换站点语言后后台与前台核心模板整页换语言()
    {
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);

        // —— 缺省中文：源语言，原文直接出 ——
        var dashboard = await site.GetAsync("/admin/", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, dashboard.StatusCode);
        Assert.Contains("<html lang=\"zh-CN\"", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("仪表盘", dashboard.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Dashboard", dashboard.Body, StringComparison.Ordinal);
        // 客户端翻译表：源语言时是空表
        Assert.Contains("<script type=\"application/json\" id=\"np-i18n\" nonce=\"", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("{\"locale\":\"zh-CN\",\"messages\":{}}", dashboard.Body, StringComparison.Ordinal);
        await AssertCapabilityDescriptionsAsync(site, "新建文章");

        var lost = await site.GetAsync("/account/lost-password", null, Ct);
        Assert.Equal(StatusCodes.Status200OK, lost.StatusCode);
        Assert.Contains("找回密码", lost.Body, StringComparison.Ordinal);

        // —— 切换站点语言（与站点设置页保存走同一条路：存站点行、刷新快照，不重建 Shell）——
        await SetLocaleAsync(site, "en-US");

        var english = await site.GetAsync("/admin/", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, english.StatusCode);
        Assert.Contains("<html lang=\"en-US\"", english.Body, StringComparison.Ordinal);
        Assert.Contains("Dashboard", english.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("仪表盘", english.Body, StringComparison.Ordinal);
        Assert.Contains("{\"locale\":\"en-US\",\"messages\":{", english.Body, StringComparison.Ordinal);
        await AssertCapabilityDescriptionsAsync(site, "Add New Posts");

        // 前台核心模板：主题翻译表里没有的词落到核心翻译表；主题自己有的（Aurora 的 en.json）仍以主题为准
        var lostEnglish = await site.GetAsync("/account/lost-password", null, Ct);
        Assert.Equal(StatusCodes.Status200OK, lostEnglish.StatusCode);
        Assert.Contains("<html lang=\"en-US\"", lostEnglish.Body, StringComparison.Ordinal);
        Assert.Contains("Lost Password", lostEnglish.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("找回密码", lostEnglish.Body, StringComparison.Ordinal);
        // 「登录」：测试站点装了 Aurora 时是主题表的 Sign in，只有核心兜底模板时是核心表的 Log In；两种都不是中文
        Assert.Matches(">(Sign in|Log In)<", lostEnglish.Body);
        Assert.DoesNotContain(">登录<", lostEnglish.Body, StringComparison.Ordinal);

        // —— 切回中文：下一请求即生效 ——
        await SetLocaleAsync(site, "zh-CN");
        var back = await site.GetAsync("/admin/", site.Admin, Ct);
        Assert.Contains("仪表盘", back.Body, StringComparison.Ordinal);
        await AssertCapabilityDescriptionsAsync(site, "新建文章");
    }

    /// <summary>能力值固定，应用、角色与账户页面的内容权限说明随请求语言切换。</summary>
    private static async Task AssertCapabilityDescriptionsAsync(AdminSite site, string expected)
    {
        var applications = await site.GetAsync(ApplicationAdminService.PagePath, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, applications.StatusCode);
        Assert.Matches("id=\"np-application-scope-content:post:create\"[^>]*>\\s*<span class=\"np-check__text\">" + Regex.Escape(expected), applications.Body);
        var roles = await site.GetAsync("/admin/roles?role=" + CoreRoles.Administrator, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, roles.StatusCode);
        Assert.Matches("id=\"np-cap-content-post-create\"[^>]*>\\s*<span class=\"np-check__text\">" + Regex.Escape(expected), roles.Body);
        var account = await site.GetAsync("/admin/account", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, account.StatusCode);
        Assert.Contains("title=\"" + expected + "\"><input type=\"checkbox\" name=\"caps\" value=\"content:post:create\"", account.Body, StringComparison.Ordinal);
    }

    /// <summary>单站点验证新页面与启动数据的翻译出口，测试译文独立于主会话维护的 PO。</summary>
    [Fact]
    public async Task 应用区域与编辑器启动数据使用请求翻译器()
    {
        var translator = new PageTranslator();
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin), typeof(EventsPlugin)], services =>
        {
            services.Configure<ThemingOptions>(options => options.Path = AdminSite.ThemesPath);
            services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) => shell.AddSingleton<ITranslator>(translator)));
        }, Ct);
        await SetLocaleAsync(site, "en-US");

        await using var scope = site.Site.CreateScope();
        var capability = scope.ServiceProvider.GetRequiredService<ICapabilityRegistry>().Find(Capabilities.SiteSettings)!;
        translator.Messages[capability.Description!] = "Manage site settings";

        var applications = await site.GetAsync(ApplicationAdminService.PagePath, site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, applications.StatusCode);
        Assert.Contains("<h1 class=\"np-h1\">Applications</h1>", applications.Body, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Applications list\"", applications.Body, StringComparison.Ordinal);
        Assert.Contains("Callback URLs", applications.Body, StringComparison.Ordinal);
        Assert.Contains("Manage site settings", applications.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(">应用<", applications.Body, StringComparison.Ordinal);

        var grants = await site.GetAsync(ApplicationAdminService.PagePath, site.Author, Ct);
        Assert.Contains("My grants", grants.Body, StringComparison.Ordinal);
        Assert.Contains("No grants yet.", grants.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"redirectUris\"", grants.Body, StringComparison.Ordinal);

        var expired = await site.FormAsync(ApplicationAdminService.ActionPath, [new("action", "create")], site.Admin, cancellationToken: Ct);
        var flashCookie = Assert.Single(expired.Headers.SetCookie, static cookie => cookie!.StartsWith("np_flash=", StringComparison.Ordinal))!;
        using var flash = JsonDocument.Parse(Uri.UnescapeDataString(flashCookie.Split(';')[0]["np_flash=".Length..]));
        Assert.Equal("The form has expired. Please try again.", flash.RootElement.GetProperty("text").GetString());
        var invalid = await Assert.ThrowsAsync<UserException>(() => scope.ServiceProvider.GetRequiredService<ApplicationAdminService>()
            .ExecuteAsync(new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues> { ["action"] = "unknown" }), Ct));
        Assert.Equal("Unknown action.", invalid.Message);

        var regions = await site.GetAsync("/admin/themes/aurora/regions", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, regions.StatusCode);
        Assert.Contains("<h1 class=\"np-h1\">Regions</h1>", regions.Body, StringComparison.Ordinal);
        Assert.Contains(">Sidebar</a>", regions.Body, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Never modified\"", regions.Body, StringComparison.Ordinal);
        var region = await site.GetAsync("/admin/themes/aurora/regions/sidebar", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, region.StatusCode);
        var regionData = EditorData(region.Body);
        Assert.Equal("Region", regionData.GetProperty("type").GetProperty("label").GetString());
        Assert.Equal("Sidebar", regionData.GetProperty("region").GetProperty("label").GetString());
        Assert.Equal("sidebar", regionData.GetProperty("region").GetProperty("name").GetString());
        Assert.Contains("\"title\":\"Sidebar\"", region.Body, StringComparison.Ordinal);

        var post = await site.GetAsync("/admin/content/post/new?editor=block", site.Admin, Ct);
        var postData = EditorData(post.Body);
        Assert.Equal("Post", postData.GetProperty("type").GetProperty("label").GetString());
        var category = Assert.Single(postData.GetProperty("taxonomies").EnumerateArray(), static taxonomy => taxonomy.GetProperty("name").GetString() == "category");
        Assert.Equal("Categories", category.GetProperty("label").GetString());
        Assert.Equal("Category", category.GetProperty("itemLabel").GetString());
        var classic = await site.GetAsync("/admin/content/post/new?editor=classic", site.Admin, Ct);
        Assert.Contains("All Category", classic.Body, StringComparison.Ordinal);
        var list = await site.GetAsync("/admin/content/post", site.Admin, Ct);
        Assert.Contains("Filter by Category", list.Body, StringComparison.Ordinal);
        var writing = await site.GetAsync(AdminPaths.WritingSettings, site.Admin, Ct);
        Assert.Contains("Default Posts Category", writing.Body, StringComparison.Ordinal);
        var events = await site.GetAsync("/admin/content/event/new?editor=block", site.Admin, Ct);
        var eventData = EditorData(events.Body);
        Assert.Equal("Events", eventData.GetProperty("type").GetProperty("label").GetString());
        Assert.Equal("Fields", eventData.GetProperty("metaBoxes").GetProperty("title").GetString());
        var page = await site.GetAsync("/admin/content/page/new?editor=block", site.Admin, Ct);
        Assert.Equal("Page", EditorData(page.Body).GetProperty("type").GetProperty("label").GetString());
        var pattern = await site.GetAsync("/admin/content/pattern/new?editor=block", site.Admin, Ct);
        Assert.Equal("Pattern", EditorData(pattern.Body).GetProperty("type").GetProperty("label").GetString());
    }

    /// <summary>读取真实页面里的启动数据。</summary>
    private static JsonElement EditorData(string html)
    {
        var match = EditorDataPattern().Match(html);
        Assert.True(match.Success, "页面上没有 np-editor-data");
        using var document = JsonDocument.Parse(match.Groups[1].Value);
        return document.RootElement.Clone();
    }

    [GeneratedRegex("<script type=\"application/json\" id=\"np-editor-data\"[^>]*>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex EditorDataPattern();

    /// <summary>只替换本场景关注的译文，其他文案沿用源语言，避免依赖尚未更新的翻译表。</summary>
    private sealed class PageTranslator : ITranslator
    {
        public Dictionary<string, string> Messages { get; } = new(StringComparer.Ordinal)
        {
            ["应用"] = "Applications",
            ["应用列表"] = "Applications list",
            ["回调地址"] = "Callback URLs",
            ["我的授权"] = "My grants",
            ["尚无授权。"] = "No grants yet.",
            ["表单已过期，请重试。"] = "The form has expired. Please try again.",
            ["不认识的操作。"] = "Unknown action.",
            ["区域"] = "Regions",
            ["侧栏"] = "Sidebar",
            ["没有修改过"] = "Never modified",
            ["文章"] = "Posts",
            ["活动"] = "Events",
            ["分类目录"] = "Categories",
            ["分类"] = "Category",
            ["所有{0}"] = "All {0}",
            ["按{0}筛选"] = "Filter by {0}",
            ["默认{0}{1}"] = "Default {0} {1}",
            ["字段"] = "Fields",
        };

        public string Locale => "en-US";
        public string Domain => TextDomains.Core;
        public string this[string text] => Messages.GetValueOrDefault(text, text);
        public string this[string text, params object?[] args] => string.Format(CultureInfo.InvariantCulture, this[text], args);
        public string Translate(string text) => this[text];
        public string TranslateContext(string context, string text) => (context, text) switch
        {
            ("内容单项", "文章") => "Post",
            ("内容单项", "页面") => "Page",
            ("内容单项", "样板") => "Pattern",
            ("内容单项", "区域") => "Region",
            _ => this[text],
        };
        public string TranslatePlural(string singular, string plural, long count) => this[count == 1 ? singular : plural];
        public string TranslatePluralContext(string context, string singular, string plural, long count) => TranslatePlural(singular, plural, count);
        public ITranslator ForDomain(string domain) => this;
    }

    private static async Task SetLocaleAsync(AdminSite site, string locale)
    {
        var store = site.Site.Services.GetRequiredService<SiteStore>();
        var current = await store.LoadAsync(Ct) ?? throw new InvalidOperationException("站点还没装好。"); // i18n: ignore
        await store.SaveAsync(current.Name, current.PrimaryUrl, locale, current.TimeZone, current.Description, Ct);
        site.Site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
    }
}
