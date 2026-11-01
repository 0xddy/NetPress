using System.Security.Claims;
using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Modules.Sitemaps;
using NetPress.Routing;
using NetPress.Samples.SeoEnhancements;
using NetPress.Settings;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>同一站点验证 SEO 增强的设置、公开边界、地图行为和插件生命周期。</summary>
public sealed class SeoEnhancementsSampleTests
{
    private const string SettingsPath = "/api/v1/settings/" + SeoEnhancementsSettings.Key;
    private const string BaseUrl = "https://seo.example.test";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SEO增强设置随请求生效且服从公开边界与站点可见性()
    {
        TypePluginSource.Entry[] builtins = [typeof(PostsPlugin), typeof(SeoPlugin), typeof(SitemapsPlugin)];
        TypePluginSource.Entry[] plugins = [.. builtins, typeof(SeoEnhancementsPlugin)];
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(plugins, cancellationToken: Ct);
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("SEO 示例站", BaseUrl, "zh-CN", "Asia/Shanghai", cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        const string title = "安全 </script><script>alert(1)</script> & 标题";
        long postId;
        await using (var scope = site.CreateScope())
        {
            var term = (await scope.ServiceProvider.GetRequiredService<ITermStore>().SaveAsync(
                new TermDraft("category") { Name = "技术", Slug = "tech" }, Ct)).Term!;
            var result = await site.Content.SaveAsync(new ContentDraft("post")
            {
                Title = title,
                Slug = "public-post",
                Status = ContentStatus.Published,
                Body = BlockTree.FromText("正文只由主题输出"),
                Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { ["category"] = [term.Id] },
            }, Ct);
            Assert.False(result.Vetoed);
            postId = result.Content!.Id;
        }

        Assert.False((await site.Content.SaveAsync(new ContentDraft("page")
        {
            Title = "关于",
            Slug = "about",
            Status = ContentStatus.Published,
        }, Ct)).Vetoed);
        var defaults = ApiClient.Json(await ApiClient.GetAsync(site, SettingsPath, users.Admin, cancellationToken: Ct)).GetProperty("values");
        Assert.True(defaults.GetProperty("includeTaxonomies").GetBoolean());
        Assert.True(defaults.GetProperty("breadcrumbs").GetBoolean());
        var post = await site.SendAsync("/public-post", Ct);
        Assert.Equal(StatusCodes.Status200OK, post.StatusCode);
        AssertBreadcrumb(post.Body, title, BaseUrl + "/public-post", "Article");
        AssertBreadcrumb((await site.SendAsync("/about", Ct)).Body, "关于", BaseUrl + "/about", "WebPage");
        await AssertMapsAsync(site, includeTaxonomies: true);

        // 不公开、密码保护与预览均不追加结构化面包屑；归档仍由内置 SEO 管理。
        foreach (var status in new[] { ContentStatus.Draft, ContentStatus.Pending, ContentStatus.Private, ContentStatus.Trashed })
        {
            Assert.False((await site.Content.SaveAsync(new ContentDraft("post")
            {
                Title = status,
                Slug = "hidden-" + status,
                Status = status,
            }, Ct)).Vetoed);
            var hidden = await site.SendAsync("/hidden-" + status, Ct);
            Assert.Equal(StatusCodes.Status404NotFound, hidden.StatusCode);
            AssertNoBreadcrumb(hidden.Body);
        }

        Assert.False((await site.Content.SaveAsync(new ContentDraft("post")
        {
            Title = "密码文章",
            Slug = "protected",
            Status = ContentStatus.Published,
            Password = "secret",
        }, Ct)).Vetoed);
        foreach (var path in new[] { "/protected", "/", "/category/tech", "/search?q=public", "/missing" })
        {
            AssertNoBreadcrumb((await site.SendAsync(path, Ct)).Body);
        }

        var preview = await site.SendAsync(ContentPreview.Path(postId), users.Admin, Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        AssertNoBreadcrumb(preview.Body);

        // 开关互不影响；设置保存后下一个请求立即读取。
        await SaveAsync(site, users.Admin, includeTaxonomies: false, breadcrumbs: true);
        await AssertMapsAsync(site, includeTaxonomies: false);
        AssertBreadcrumb((await site.SendAsync("/public-post", Ct)).Body, title, BaseUrl + "/public-post", "Article");
        await SaveAsync(site, users.Admin, includeTaxonomies: true, breadcrumbs: false);
        await AssertMapsAsync(site, includeTaxonomies: true);
        var disabled = (await site.SendAsync("/public-post", Ct)).Body;
        AssertNoBreadcrumb(disabled);
        Assert.Contains("\"@type\":\"Article\"", disabled, StringComparison.Ordinal);
        await SaveAsync(site, users.Admin, includeTaxonomies: true, breadcrumbs: true);
        AssertBreadcrumb((await site.SendAsync("/public-post", Ct)).Body, title, BaseUrl + "/public-post", "Article");

        await VisibilityAsync(site, false);
        AssertNoBreadcrumb((await site.SendAsync("/public-post", Ct)).Body);
        foreach (var path in new[] { "/sitemap.xml", "/sitemap-post.xml", "/sitemap-tax-category.xml" })
        {
            Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(path, Ct)).StatusCode);
        }

        await VisibilityAsync(site, true);
        AssertBreadcrumb((await site.SendAsync("/public-post", Ct)).Body, title, BaseUrl + "/public-post", "Article");

        // 停用后内置地图恢复；重新启用仍读取持久化设置。
        await SaveAsync(site, users.Admin, includeTaxonomies: false, breadcrumbs: false);
        Assert.True((await site.ReloadAsync(builtins, Ct)).Succeeded);
        await AssertMapsAsync(site, includeTaxonomies: true);
        AssertNoBreadcrumb((await site.SendAsync("/public-post", Ct)).Body);
        await using var restarted = await factory.CreateAsync(plugins, cancellationToken: Ct);
        var persisted = ApiClient.Json(await ApiClient.GetAsync(restarted, SettingsPath, users.Admin, cancellationToken: Ct)).GetProperty("values");
        Assert.False(persisted.GetProperty("includeTaxonomies").GetBoolean());
        Assert.False(persisted.GetProperty("breadcrumbs").GetBoolean());
        await AssertMapsAsync(restarted, includeTaxonomies: false);
        AssertNoBreadcrumb((await restarted.SendAsync("/public-post", Ct)).Body);
    }

    private static void AssertBreadcrumb(string html, string title, string url, string builtinType)
    {
        using var document = new HtmlParser().ParseDocument(html);
        var scripts = document.QuerySelectorAll("script[type='application/ld+json']");
        var breadcrumbScript = Assert.Single(scripts, static script => script.TextContent.Contains("BreadcrumbList", StringComparison.Ordinal));
        Assert.DoesNotContain("</script>", breadcrumbScript.TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("正文只由主题输出", breadcrumbScript.TextContent, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(breadcrumbScript.TextContent);
        Assert.Equal("https://schema.org", json.RootElement.GetProperty("@context").GetString());
        var items = json.RootElement.GetProperty("itemListElement").EnumerateArray().ToArray();
        Assert.Equal(2, items.Length);
        Assert.Equal(1, items[0].GetProperty("position").GetInt32());
        Assert.Equal("SEO 示例站", items[0].GetProperty("name").GetString());
        Assert.Equal(BaseUrl + "/", items[0].GetProperty("item").GetString());
        Assert.Equal(2, items[1].GetProperty("position").GetInt32());
        Assert.Equal(title, items[1].GetProperty("name").GetString());
        Assert.Equal(url, items[1].GetProperty("item").GetString());
        Assert.Single(scripts, script => script.TextContent.Contains("\"@type\":\"" + builtinType + "\"", StringComparison.Ordinal));
        Assert.Contains("property=\"og:type\"", html, StringComparison.Ordinal);
    }

    private static void AssertNoBreadcrumb(string html) => Assert.DoesNotContain("BreadcrumbList", html, StringComparison.Ordinal);

    private static async Task AssertMapsAsync(TestSite site, bool includeTaxonomies)
    {
        var index = await site.SendAsync("/sitemap.xml", Ct);
        Assert.Equal(StatusCodes.Status200OK, index.StatusCode);
        Assert.Equal(includeTaxonomies, index.Body.Contains("/sitemap-tax-category.xml", StringComparison.Ordinal));
        Assert.Equal(includeTaxonomies, index.Body.Contains("/sitemap-tax-tag.xml", StringComparison.Ordinal));
        var taxonomy = await site.SendAsync("/sitemap-tax-category.xml", Ct);
        Assert.Equal(includeTaxonomies ? StatusCodes.Status200OK : StatusCodes.Status404NotFound, taxonomy.StatusCode);
        if (includeTaxonomies)
        {
            Assert.Contains(BaseUrl + "/category/tech", taxonomy.Body, StringComparison.Ordinal);
        }

        var posts = await site.SendAsync("/sitemap-post.xml", Ct);
        Assert.Equal(StatusCodes.Status200OK, posts.StatusCode);
        Assert.Contains(BaseUrl + "/public-post", posts.Body, StringComparison.Ordinal);
    }

    private static async Task SaveAsync(TestSite site, ClaimsPrincipal user, bool includeTaxonomies, bool breadcrumbs) =>
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", SettingsPath,
            new { includeTaxonomies, breadcrumbs }, user, cancellationToken: Ct)).StatusCode);

    private static async Task VisibilityAsync(TestSite site, bool visible)
    {
        await using var scope = site.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
        await options.SaveReadingAsync(await options.ReadingAsync(Ct) with { SearchEngineVisible = visible }, Ct);
    }
}
