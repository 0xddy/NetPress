using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Modules.Posts;
using NetPress.Samples.Events;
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

        // 缺省中文也从显式资源读取。
        var dashboard = await site.GetAsync("/admin/", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, dashboard.StatusCode);
        Assert.Contains("<html lang=\"zh-CN\"", dashboard.Body, StringComparison.Ordinal);
        Assert.Contains("仪表盘", dashboard.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Dashboard", VisibleText(dashboard.Body), StringComparison.Ordinal);
        // 中英文都提供按模块组织的客户端资源。
        Assert.Contains("<script type=\"application/json\" id=\"np-i18n\" nonce=\"", dashboard.Body, StringComparison.Ordinal);
        AssertClientTranslations(dashboard.Body, "zh-CN", "保存", "区块移动会与所涉及的模板部件一起保存。",
            galleryNavigation: ("导航按钮类型", "图标", "文本", "两者"));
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
        Assert.DoesNotContain("仪表盘", VisibleText(english.Body), StringComparison.Ordinal);
        AssertClientTranslations(english.Body, "en-US", "Save", "The block move will be saved with the affected template parts.",
            galleryNavigation: ("Navigation button type", "Icon", "Text", "Both"));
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
        await using var site = await AdminSite.CreateWithClassicEditorAsync([typeof(PostsPlugin), typeof(EventsPlugin)], Ct, AdminSite.ThemesPath, "aurora", hostServices: services =>
        {
            services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) =>
            {
                shell.AddSingleton<IStringLocalizer>(translator);
                shell.AddSingleton<IStringLocalizerFactory>(new PageLocalizerFactory(translator));
            }));
        });
        await SetLocaleAsync(site, "en-US");

        await using var scope = site.Site.CreateScope();
        var capability = scope.ServiceProvider.GetRequiredService<ICapabilityRegistry>().Find(Capabilities.SiteSettings)!;
        Assert.Equal("CapabilityRegistry.SiteSettings", capability.Description);
        translator.Messages[capability.Description!] = "Manage site settings";

        // 与系统文案相同的用户内容也必须原样保存，不能靠中文原文匹配资源。
        var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(
            new ContentDraft("post") { Title = "应用", AuthorId = site.Admin.GetUserId() }, Ct);
        Assert.False(saved.Vetoed);
        var term = await scope.ServiceProvider.GetRequiredService<ITermStore>().SaveAsync(
            new TermDraft(PostsPlugin.CategoryTaxonomy) { Name = "字段", Slug = "user-label" }, Ct);
        Assert.False(term.Vetoed);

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
        // 主题清单和插件仍可提供自定义中文标签，它们不是可翻译资源键。
        Assert.Contains(">侧栏</a>", regions.Body, StringComparison.Ordinal);
        Assert.Contains("<span>No region blocks</span>", regions.Body, StringComparison.Ordinal);
        var region = await site.GetAsync("/admin/themes/aurora/regions/sidebar", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, region.StatusCode);
        var regionData = EditorData(region.Body);
        Assert.Equal("Region", regionData.GetProperty("type").GetProperty("label").GetString());
        Assert.Equal("侧栏", regionData.GetProperty("region").GetProperty("label").GetString());
        Assert.Equal("sidebar", regionData.GetProperty("region").GetProperty("name").GetString());
        var contextMatch = ModuleContextPattern().Match(region.Body);
        Assert.True(contextMatch.Success, "区域页面没有模块上下文");
        using var regionContext = JsonDocument.Parse(contextMatch.Groups[1].Value);
        Assert.Equal("侧栏", regionContext.RootElement.GetProperty("page").GetProperty("title").GetString());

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
        var savedPost = await site.GetAsync($"/api/v1/content/post/{saved.Content!.Id}", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, savedPost.StatusCode);
        using var savedData = JsonDocument.Parse(savedPost.Body);
        Assert.Equal("应用", savedData.RootElement.GetProperty("title").GetString());
        var userTerms = await site.GetAsync("/admin/terms/category", site.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, userTerms.StatusCode);
        Assert.Contains("字段", userTerms.Body, StringComparison.Ordinal);
        var writing = await site.GetAsync(AdminPaths.WritingSettings, site.Admin, Ct);
        Assert.Contains("Default Posts Category", writing.Body, StringComparison.Ordinal);
        var events = await site.GetAsync("/admin/content/event/new?editor=block", site.Admin, Ct);
        var eventData = EditorData(events.Body);
        Assert.Equal("活动", eventData.GetProperty("type").GetProperty("label").GetString());
        Assert.Equal("Fields", eventData.GetProperty("metaBoxes").GetProperty("title").GetString());
        var page = await site.GetAsync("/admin/content/page/new?editor=block", site.Admin, Ct);
        Assert.Equal("Page", EditorData(page.Body).GetProperty("type").GetProperty("label").GetString());
        var pattern = await site.GetAsync("/admin/content/pattern/new?editor=block", site.Admin, Ct);
        Assert.Equal("Pattern", EditorData(pattern.Body).GetProperty("type").GetProperty("label").GetString());
    }

    /// <summary>单站点验证相同声明键按模块隔离，核心句子与用户内容保持各自语义。</summary>
    [Fact]
    public async Task 同名元数据键按插件归属翻译且不重复翻译菜单()
    {
        await using var site = await AdminSite.CreateWithClassicEditorAsync([typeof(PostsPlugin), typeof(AlphaPlugin), typeof(BetaPlugin)], Ct, hostServices: services =>
        {
            services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) =>
                {
                    var factory = new MetadataLocalizerFactory();
                    shell.AddSingleton<IStringLocalizerFactory>(factory);
                    shell.AddSingleton(factory.Create(TextDomains.Core, string.Empty));
                }));
        });
        await using var scope = site.Site.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(
            new ContentDraft("alpha") { Title = "应用", AuthorId = site.Admin.GetUserId() }, Ct);
        Assert.False(saved.Vetoed);
        var keyedTitle = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(
            new ContentDraft("alpha") { Title = "Shared.Label", AuthorId = site.Admin.GetUserId() }, Ct);
        Assert.False(keyedTitle.Vetoed);
        foreach (var (name, label) in new[] { ("alpha", "Alpha label"), ("beta", "Beta label") })
        {
            var edit = await site.GetAsync("/admin/content/" + name + "/new?editor=classic", site.Admin, Ct);
            Assert.Equal(StatusCodes.Status200OK, edit.StatusCode);
            Assert.Contains(">" + label + "</a>", edit.Body, StringComparison.Ordinal);
            Assert.Contains("Alpha label", edit.Body, StringComparison.Ordinal);
            Assert.Contains("Beta label", edit.Body, StringComparison.Ordinal);
            Assert.Contains(label + " field", edit.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("WRONG DOMAIN", edit.Body, StringComparison.Ordinal);
            var block = await site.GetAsync("/admin/content/" + name + "/new?editor=block", site.Admin, Ct);
            Assert.Equal(label, EditorData(block.Body).GetProperty("type").GetProperty("label").GetString());
            var settings = await site.GetAsync("/admin/settings/" + name, site.Admin, Ct);
            Assert.Contains(label + " field", settings.Body, StringComparison.Ordinal);
        }
        var list = await site.GetAsync("/admin/content/alpha", site.Admin, Ct);
        Assert.Contains(">应用</a>", list.Body, StringComparison.Ordinal);
        Assert.Contains(">Shared.Label</a>", list.Body, StringComparison.Ordinal);
        var home = await site.GetAsync("/admin/", site.Admin, Ct);
        Assert.Contains("仪表盘", VisibleText(home.Body), StringComparison.Ordinal);
    }

    /// <summary>去掉脚本再检查可见页面，资源键本身不属于显示文案。</summary>
    private static string VisibleText(string html) => ScriptPattern().Replace(html, "");

    [GeneratedRegex("<script\\b[^>]*>.*?</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ScriptPattern();

    public sealed class AlphaPlugin : Plugin
    {
        public override void Configure(IShellBuilder shell) => ConfigureMetadata(shell, "alpha");
    }

    public sealed class BetaPlugin : Plugin
    {
        public override void Configure(IShellBuilder shell) => ConfigureMetadata(shell, "beta");
    }

    private static void ConfigureMetadata(IShellBuilder shell, string name)
    {
        shell.ContentTypes.Add(name, type => type.Label("Shared.Label").Supports(ContentFeature.Title | ContentFeature.Body)
            .Admin().Fields(fields => fields.Text("note", "Shared.Field")));
        shell.Admin.Menu.Add(name + ":menu", "Shared.Label", "/admin/settings/" + name);
        shell.Admin.Commands.Add(name + ":command", "Shared.Label", "/admin/settings/" + name);
        shell.Admin.Settings.Add(name, page => page.Title("Shared.Label").Fields(fields => fields.Text("note", "Shared.Field")));
    }

    private sealed class MetadataLocalizerFactory : IStringLocalizerFactory
    {
        public IStringLocalizer Create(Type resourceSource) => I18n.Source;

        public IStringLocalizer Create(string baseName, string location)
        {
            var label = baseName.EndsWith("alpha-plugin", StringComparison.OrdinalIgnoreCase) ? "Alpha label"
                : baseName.EndsWith("beta-plugin", StringComparison.OrdinalIgnoreCase) ? "Beta label" : null;
            var result = new PageTranslator();
            result.Messages.Clear();
            result.Messages["Alpha label"] = "WRONG DOMAIN";
            result.Messages["Beta label"] = "WRONG DOMAIN";
            if (label is not null)
            {
                result.Messages["Shared.Label"] = label;
                result.Messages["Shared.Field"] = label + " field";
                result.Messages["Dashboard.Dashboard"] = "WRONG DOMAIN";
            }
            else
            {
                result.Messages["Shared.Label"] = "WRONG DOMAIN";
                result.Messages["Shared.Field"] = "WRONG DOMAIN";
            }
            return result;
        }
    }

    private sealed class PageLocalizerFactory(PageTranslator translator) : IStringLocalizerFactory
    {
        public IStringLocalizer Create(Type resourceSource) => translator;

        public IStringLocalizer Create(string baseName, string location) => translator;
    }

    /// <summary>读取真实页面里的启动数据。</summary>
    private static JsonElement EditorData(string html)
    {
        var match = EditorDataPattern().Match(html);
        Assert.True(match.Success, "页面上没有 np-editor-data");
        using var document = JsonDocument.Parse(match.Groups[1].Value);
        return document.RootElement.Clone();
    }

    /// <summary>解析真实页面的客户端资源，不依赖 JSON 转义和属性顺序。</summary>
    private static void AssertClientTranslations(string html, string locale, string save, string linkedMove,
        (string NavigationType, string Icon, string Text, string Both) galleryNavigation)
    {
        var match = ClientTranslationsPattern().Match(html);
        Assert.True(match.Success, "页面上没有 np-i18n");
        using var document = JsonDocument.Parse(match.Groups[1].Value);
        var root = document.RootElement;
        Assert.Equal(locale, root.GetProperty("locale").GetString());
        Assert.False(root.TryGetProperty("messages", out _));
        var core = root.GetProperty("domains").GetProperty(TextDomains.Core);
        var messages = core.GetProperty("messages");
        Assert.Equal(save, messages.GetProperty("Common.Save").GetString());
        Assert.Equal(linkedMove, messages.GetProperty("TemplateWorkbench.LinkedMove").GetString());
        Assert.Equal(galleryNavigation.NavigationType, messages.GetProperty("GalleryLink.NavigationType").GetString());
        Assert.Equal(galleryNavigation.Icon, messages.GetProperty("GalleryLink.Icon").GetString());
        Assert.Equal(galleryNavigation.Text, messages.GetProperty("GalleryLink.Text").GetString());
        Assert.Equal(galleryNavigation.Both, messages.GetProperty("GalleryLink.Both").GetString());
        Assert.Equal(JsonValueKind.Object, core.GetProperty("plurals").ValueKind);
    }

    [GeneratedRegex("<script type=\"application/json\" id=\"np-i18n\"[^>]*>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex ClientTranslationsPattern();

    [GeneratedRegex("<script type=\"application/json\" id=\"np-editor-data\"[^>]*>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex EditorDataPattern();

    [GeneratedRegex("<script type=\"application/json\" data-np-ctx[^>]*>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex ModuleContextPattern();

    /// <summary>以官方接口替换场景关注的稳定键，其余文案由 SDK 中文资源兜底。</summary>
    private sealed class PageTranslator : IStringLocalizer
    {
        public Dictionary<string, string> Messages { get; } = new(StringComparer.Ordinal)
        {
            ["Linktoolbar.Apply"] = "Applications",
            ["ApplicationsPage.ApplicationList"] = "Applications list",
            ["ApplicationsPage.RedirectURI"] = "Callback URLs",
            ["ApplicationsPage.MyAuthorizations"] = "My grants",
            ["ApplicationsPage.NoAuthorizationsYet"] = "No grants yet.",
            ["AdminAction.TheFormHasExpiredPleaseTryAgain"] = "The form has expired. Please try again.",
            ["AccountAction.UnrecognizedAction"] = "Unknown action.",
            ["RegionEditorPage.Area"] = "Regions",
            ["RegionsPage.Empty"] = "No region blocks",
            ["Linkoptions.Posts"] = "Posts",
            ["QueryPanel.Categories"] = "Categories",
            ["CreatePatternDialog.Category"] = "Category",
            ["ContentEdit.All"] = "All {0}",
            ["ContentList.FilterBy"] = "Filter by {0}",
            ["WritingSettingsPage.Default"] = "Default {0} {1}",
            ["AuditWriter.Field"] = "Fields",
            ["内容单项\u0004BlockEditorPage.Post"] = "Post",
            ["内容单项\u0004BlockEditorPage.Page"] = "Page",
            ["内容单项\u0004BlockEditorPage.Pattern"] = "Pattern",
            ["内容单项\u0004BlockEditorPage.Region"] = "Region",
        };

        public LocalizedString this[string name] => Messages.TryGetValue(name, out var value)
            ? new LocalizedString(name, value)
            : I18n.Source[name];

        public LocalizedString this[string name, params object[] arguments]
        {
            get
            {
                var value = this[name];
                return new LocalizedString(name, string.Format(CultureInfo.CurrentCulture, value.Value, arguments), value.ResourceNotFound);
            }
        }

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) =>
            Messages.Select(static item => new LocalizedString(item.Key, item.Value));
    }

    private static async Task SetLocaleAsync(AdminSite site, string locale)
    {
        var store = site.Site.Services.GetRequiredService<SiteStore>();
        var current = await store.LoadAsync(Ct) ?? throw new InvalidOperationException("站点还没装好。"); // i18n: ignore
        await store.SaveAsync(current.Name, current.PrimaryUrl, locale, current.TimeZone, current.Description, Ct);
        site.Site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
    }
}
