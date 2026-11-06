using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Transfer;
using NetPress.Transfer.Html;

namespace NetPress.Contents.Tests;

/// <summary>
/// 样板与同步样板（42 第 2 周）。一条场景——插件在 <c>Configure</c> 里登记样板与分类（重名、冒充 <c>user/</c> 都拒绝），主题的 <c>patterns/*.json</c> 带 title 的进插入器；
/// 编辑经 REST 存同步与不同步的用户样板（投稿者不能存）；<c>GET /api/v1/patterns</c> 汇总三种来源、按内容类型筛、分类带术语 ID；
/// <c>core/pattern-ref</c> 不进插入器，前台现读样板（改样板处处变、样板转草稿就不出、自引用只展开一层），预览里读不到给占位。
/// </summary>
public sealed class PatternTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 插件主题与用户样板汇总同步样板前台现读()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(PatternSamplePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // —— 步骤：注册表 ——
        var registry = site.Shell.Services.GetRequiredService<IBlockPatternRegistry>();
        string[] overlayNames = ["core/navigation-overlay", "core/navigation-overlay-black-bg", "core/navigation-overlay-accent-bg", "core/navigation-overlay-centered", "core/navigation-overlay-centered-with-extras"];
        Assert.Equal(["core/query-posts", "core/query-grid", .. overlayNames, "samples/pricing"], registry.All.Select(static p => p.Name));
        var pricing = registry.Find("samples/pricing")!;
        Assert.Equal(("samples/pricing", "netpress.tests.pattern-sample-plugin", BlockPatternSource.Plugin), (pricing.Name, pricing.Owner, pricing.Source));
        Assert.Equal(["重复", "冒充"], PatternSamplePlugin.Refused);
        Assert.Contains(registry.Categories, static c => c.Name == "featured" && NetPress.Localization.I18n.Source[c.Label].Value == "精选");
        var localizedCategories = await site.Services.GetRequiredService<IBlockPatterns>().CategoriesAsync(Ct);
        Assert.Contains(localizedCategories, static category => category.Name == "featured" && category.Label == "精选");

        // —— 步骤：存用户样板（分类先建术语） ——
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", "/api/v1/content/pattern", new { title = "投稿者的样板", status = "draft" }, users.Contributor, cancellationToken: Ct)).StatusCode);
        var contact = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/terms/pattern-category", new { name = "联系", slug = "contact" }, users.Admin, cancellationToken: Ct)).GetProperty("id").GetInt64();
        var faq = ApiClient.Json(await ApiClient.SendAsync(site, "POST", "/api/v1/terms/pattern-category", new { name = "常见问题", slug = "faq" }, users.Admin, cancellationToken: Ct)).GetProperty("id").GetInt64();
        var footer = await CreateAsync("页脚联系方式", "电话 123", PatternContent.Synced, contact);
        var tip = await CreateAsync("提示框", "小提示", PatternContent.Unsynced, faq);

        async Task<long> CreateAsync(string title, string text, string sync, long category)
        {
            var response = await ApiClient.SendAsync(site, "POST", "/api/v1/content/pattern", new
            {
                title,
                status = "published",
                body = new { v = 1, blocks = new[] { new { type = "core/paragraph", attrs = new { text } } } },
                fields = new Dictionary<string, string> { [PatternContent.SyncStatusField] = sync },
                terms = new Dictionary<string, long[]> { [PatternContent.CategoryTaxonomy] = [category] },
            }, users.Editor, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status201Created, response.StatusCode);
            return ApiClient.Json(response).GetProperty("id").GetInt64();
        }

        // —— 步骤：GET /patterns ——
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/patterns", cancellationToken: Ct)).StatusCode);
        var listed = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/patterns?type=post", users.Author, cancellationToken: Ct));
        var items = listed.GetProperty("items").EnumerateArray().ToDictionary(static i => i.GetProperty("name").GetString()!);
        Assert.Equal(["core/query-posts", "core/query-grid", .. overlayNames, "samples/pricing", "aurora/hero", $"user/{tip}", $"user/{footer}"], items.Keys);   // 核心与插件 → 主题 → 用户（按标题）
        Assert.Equal(("theme", "欢迎横幅", "banner,featured"), (items["aurora/hero"].GetProperty("source").GetString(), items["aurora/hero"].GetProperty("title").GetString(), string.Join(',', items["aurora/hero"].GetProperty("categories").EnumerateArray().Select(static c => c.GetString()))));
        Assert.Equal(("user", true, footer, "contact"), (items[$"user/{footer}"].GetProperty("source").GetString(), items[$"user/{footer}"].GetProperty("synced").GetBoolean(), items[$"user/{footer}"].GetProperty("id").GetInt64(), items[$"user/{footer}"].GetProperty("categories")[0].GetString()));
        Assert.False(items[$"user/{tip}"].GetProperty("synced").GetBoolean());
        Assert.All(items.Values, static item => Assert.False(item.GetProperty("canEdit").GetBoolean()));
        foreach (var principal in new[] { users.Editor, users.Admin })
        {
            var editablePatterns = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/patterns", principal, cancellationToken: Ct)).GetProperty("items").EnumerateArray().ToArray();
            Assert.True(editablePatterns.Single(item => item.GetProperty("id").ValueKind == JsonValueKind.Number && item.GetProperty("id").GetInt64() == footer).GetProperty("canEdit").GetBoolean());
            Assert.All(editablePatterns.Where(static item => item.GetProperty("source").GetString() != "user"), static item => Assert.False(item.GetProperty("canEdit").GetBoolean()));
        }
        Assert.Equal("小提示", items[$"user/{tip}"].GetProperty("content").GetProperty("blocks")[0].GetProperty("attrs").GetProperty("text").GetString());
        var categories = listed.GetProperty("categories").EnumerateArray().ToDictionary(static c => c.GetProperty("name").GetString()!);
        Assert.Equal(("联系", contact), (categories["contact"].GetProperty("label").GetString(), categories["contact"].GetProperty("termId").GetInt64()));   // 核心分类，有同名术语
        Assert.Equal(("常见问题", faq), (categories["faq"].GetProperty("label").GetString(), categories["faq"].GetProperty("termId").GetInt64()));     // 只在术语里
        Assert.Equal(JsonValueKind.Null, categories["pricing"].GetProperty("termId").ValueKind);
        var forPages = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/patterns?type=page", users.Author, cancellationToken: Ct));
        Assert.DoesNotContain(forPages.GetProperty("items").EnumerateArray(), static i => i.GetProperty("name").GetString() == "samples/pricing");   // 只给文章用

        // —— 步骤：核心覆盖层设计可列出、预览、保存应用；行动号召随站点语言生成 ——
        var siteStore = site.Services.GetRequiredService<SiteStore>();
        var currentSite = (await siteStore.LoadAsync(Ct))!;
        var insertedOverlays = new List<(long Id, string Body)>();
        foreach (var locale in new[] { "zh-CN", "en-US" })
        {
            await siteStore.SaveAsync(currentSite.Name, currentSite.PrimaryUrl, locale, currentSite.TimeZone, currentSite.Description, Ct);
            site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
            await using (var readScope = site.CreateScope())
            {
                var contents = readScope.ServiceProvider.GetRequiredService<IContentStore>();
                foreach (var (id, body) in insertedOverlays)
                    Assert.Equal(body, (await contents.GetAsync(id, Ct))!.Body.ToJson());
            }
            var localized = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/patterns", users.Editor, cancellationToken: Ct));
            var overlays = localized.GetProperty("items").EnumerateArray().Where(item => overlayNames.Contains(item.GetProperty("name").GetString())).ToArray();
            Assert.Equal(overlayNames.Length, overlays.Length);
            Assert.Contains(localized.GetProperty("categories").EnumerateArray(), category => category.GetProperty("name").GetString() == "navigation" && category.GetProperty("label").GetString() == (locale == "zh-CN" ? "导航" : "Navigation"));
            string[] titles = locale == "zh-CN" ? ["导航覆盖层", "黑色背景覆盖层", "橙色背景覆盖层", "覆盖层导航居中", "带有站点信息和行动号召的覆盖层"] : ["Navigation Overlay", "Overlay with black background", "Overlay with orange background", "Overlay with centered navigation", "Overlay with site info and CTA"];
            Assert.Equal(titles, overlays.Select(static item => item.GetProperty("title").GetString()));
            foreach (var item in overlays)
            {
                Assert.Equal("navigation", Assert.Single(item.GetProperty("categories").EnumerateArray()).GetString());
                Assert.Equal("core/template-part/navigation-overlay", Assert.Single(item.GetProperty("blockTypes").EnumerateArray()).GetString());
                var design = item.GetProperty("name").GetString();
                if (locale != "zh-CN" && design != "core/navigation-overlay-centered-with-extras")
                    continue;
                var content = item.GetProperty("content");
                var root = content.GetProperty("blocks")[0];
                var preview = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = root }, users.Editor, cancellationToken: Ct);
                Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
                var previewHtml = ApiClient.Json(preview).GetProperty("html").GetString()!;
                Assert.Contains("np-navigation__custom-close", previewHtml, StringComparison.Ordinal);
                Assert.Contains("min-height:100vh", previewHtml, StringComparison.Ordinal);
                Assert.Contains("np-navigation__list", previewHtml, StringComparison.Ordinal);
                Assert.Contains("is-vertical", previewHtml, StringComparison.Ordinal);
                Assert.Contains(design switch
                {
                    "core/navigation-overlay-black-bg" => "background-color:#000000",
                    "core/navigation-overlay-accent-bg" => "background-color:#f57600",
                    "core/navigation-overlay-centered" => "background-color:#eeeeee",
                    _ => "has-white-background-color",
                }, previewHtml, StringComparison.Ordinal);
                if (design == "core/navigation-overlay-accent-bg")
                {
                    Assert.Contains("np-site-title", previewHtml, StringComparison.Ordinal);
                    Assert.Contains("height:10rem", previewHtml, StringComparison.Ordinal);
                    Assert.Contains("line-height:0.8", previewHtml, StringComparison.Ordinal);
                    Assert.Contains("np-grid-span-0-0-at-2-2", previewHtml, StringComparison.Ordinal);
                }
                if (design == "core/navigation-overlay-centered-with-extras")
                {
                    var blocks = BlockTree.Parse(content.GetRawText()).Flatten().ToArray();
                    var logo = Assert.Single(blocks, static block => block.Type == "core/site-logo");
                    Assert.Equal(80, logo.Attrs!.Value.GetProperty("width").GetInt32());
                    Assert.False(logo.Attrs.Value.GetProperty("isLink").GetBoolean());
                    Assert.Equal("center", logo.GetString("align"));
                    Assert.Equal("is-style-rounded", logo.GetString("className"));
                    var menu = Assert.Single(blocks, static block => block.Type == "core/navigation");
                    Assert.Equal("uppercase", menu.GetString("textTransform"));
                    Assert.Equal("never", menu.GetString("overlayMenu"));
                    var buttons = blocks.Where(static block => block.Type == "core/button").ToArray();
                    Assert.Equal(2, buttons.Length);
                    Assert.All(buttons, static button => Assert.Null(button.GetString("url")));
                    Assert.Null(buttons[1].GetString("text"));
                    Assert.Contains(locale == "zh-CN" ? "了解我们如何帮助您的业务。" : "Find out how we can help your business.", previewHtml, StringComparison.Ordinal);
                    Assert.Contains(locale == "zh-CN" ? "<a href=\"#\">了解更多</a>" : "<a href=\"#\">Learn more</a>", previewHtml, StringComparison.Ordinal);
                    Assert.Contains(locale == "zh-CN" ? "立即开始！" : "Get started today!", previewHtml, StringComparison.Ordinal);
                    Assert.Contains("border-top-color:#eeeeee;border-top-width:1px", previewHtml, StringComparison.Ordinal);
                    Assert.Contains("has-padding-top-50", previewHtml, StringComparison.Ordinal);
                    Assert.Contains("has-padding-bottom-60", previewHtml, StringComparison.Ordinal);
                    Assert.Contains("text-transform:uppercase", previewHtml, StringComparison.Ordinal);
                }
                await using var applyScope = site.CreateScope();
                var contents = applyScope.ServiceProvider.GetRequiredService<IContentStore>();
                var applied = await contents.SaveAsync(new ContentDraft("page") { Title = "覆盖层设计", Body = BlockTree.Parse(content.GetRawText()) }, Ct);
                Assert.False(applied.Vetoed, string.Join("；", applied.Messages));
                Assert.Equal(content.GetProperty("blocks")[0].GetProperty("children").GetArrayLength(), applied.Content!.Body.Blocks[0].Children.Count);
                Assert.DoesNotContain(applied.Content.Body.Flatten(), static block => block.NeedsReview || block.Type == "core/navigation-link");
                if (design == "core/navigation-overlay-centered-with-extras")
                {
                    var blocks = applied.Content.Body.Flatten().ToArray();
                    var cta = Assert.Single(blocks, static block => block.Attrs is { } attrs && attrs.TryGetProperty("borderTop", out _));
                    Assert.Equal("#eeeeee", cta.Attrs!.Value.GetProperty("borderTop").GetProperty("color").GetString());
                    Assert.Equal(2, blocks.Count(static block => block.Type == "core/button"));
                    Assert.Equal("is-style-rounded", Assert.Single(blocks, static block => block.Type == "core/site-logo").GetString("className"));
                    insertedOverlays.Add((applied.Content.Id, applied.Content.Body.ToJson()));
                }
            }
        }
        await siteStore.SaveAsync(currentSite.Name, currentSite.PrimaryUrl, currentSite.Locale, currentSite.TimeZone, currentSite.Description, Ct);
        site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();
        await using (var readScope = site.CreateScope())
        {
            var contents = readScope.ServiceProvider.GetRequiredService<IContentStore>();
            foreach (var (id, body) in insertedOverlays)
                Assert.Equal(body, (await contents.GetAsync(id, Ct))!.Body.ToJson());
        }

        // —— 步骤：引用区块不进插入器 ——
        var definitions = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/blocks", users.Author, cancellationToken: Ct)).GetProperty("items").EnumerateArray();
        var reference = definitions.Single(static d => d.GetProperty("name").GetString() == PatternContent.RefBlock);
        Assert.False(reference.GetProperty("supports").GetProperty("inserter").GetBoolean());

        // —— 步骤：前台现读 ——
        long loopId;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var post = await contents.SaveAsync(new ContentDraft("post") { Title = "有样板的文章", Slug = "with-pattern", Status = ContentStatus.Published, Body = TextAndRef("正文", footer) }, Ct);
            Assert.False(post.Vetoed, string.Join("；", post.Messages));
            Assert.False((await contents.SaveAsync(new ContentDraft("post") { Title = "另一篇", Slug = "also-pattern", Status = ContentStatus.Published, Body = TextAndRef("另一篇正文", footer) }, Ct)).Vetoed);

            // 自己引用自己的样板：只展开一层
            var loop = (await contents.SaveAsync(new ContentDraft(PatternContent.Type) { Title = "套娃", Status = ContentStatus.Published }, Ct)).Content!;
            loopId = loop.Id;
            Assert.False((await contents.SaveAsync(loop.ToDraft() with { Body = TextAndRef("套娃一层", loopId) }, Ct)).Vetoed);
        }

        Assert.Contains("电话 123", (await site.SendAsync("/with-pattern", Ct)).Body, StringComparison.Ordinal);
        await UpdateAsync(footer, static c => c.ToDraft() with { Body = Tree("""[{"type":"core/paragraph","attrs":{"text":"电话 456"}}]""") });
        foreach (var path in new[] { "/with-pattern", "/also-pattern" })
        {
            var updated = (await site.SendAsync(path, Ct)).Body;
            Assert.Contains("电话 456", updated, StringComparison.Ordinal);   // 改样板，用到它的两篇一起变
            Assert.DoesNotContain("电话 123", updated, StringComparison.Ordinal);
        }
        await UpdateAsync(footer, static c => c.ToDraft() with { Status = ContentStatus.Draft });
        var drafted = (await site.SendAsync("/with-pattern", Ct)).Body;
        Assert.Contains("正文", drafted, StringComparison.Ordinal);
        Assert.DoesNotContain("电话 456", drafted, StringComparison.Ordinal);   // 样板不是已发布就不出

        var render = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = new { type = PatternContent.RefBlock, attrs = new { @ref = loopId } } }, users.Author, cancellationToken: Ct);
        var html = ApiClient.Json(render).GetProperty("html").GetString()!;
        Assert.Equal(2, html.Split("套娃一层").Length);   // 只展开一次
        Assert.Contains("样板引用了自己", html, StringComparison.Ordinal);
        Assert.Contains($"content:{loopId}", ApiClient.Json(render).GetProperty("cacheTags").EnumerateArray().Select(static t => t.GetString()));
        var missing = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = new { type = PatternContent.RefBlock, attrs = new { @ref = footer } } }, users.Author, cancellationToken: Ct);
        Assert.Contains("样板已删除或未发布", ApiClient.Json(missing).GetProperty("html").GetString(), StringComparison.Ordinal);

        // —— 步骤：参考站原生设计经公开 WXR 导入，不依赖 NetPress 私有元数据 ——
        await using (var importScope = site.CreateScope())
        {
            var native = $$"""
                <rss version="2.0" xmlns:wp="http://wordpress.org/export/1.2/" xmlns:content="http://purl.org/rss/1.0/modules/content/"><channel>
                <title>WordPress</title><link>https://reference.invalid</link><wp:wxr_version>1.2</wp:wxr_version><item>
                <title>原生居中覆盖层</title><wp:post_id>0</wp:post_id><wp:post_name>native-centered-overlay</wp:post_name><wp:post_type>page</wp:post_type><wp:status>draft</wp:status>
                <content:encoded><![CDATA[{{NativeCenteredOverlay}}]]></content:encoded></item></channel></rss>
                """;
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(native));
            var imported = await importScope.ServiceProvider.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions(), Ct);
            Assert.Equal(1, imported.Contents);
            Assert.Empty(imported.Problems);
            var importedPage = (await importScope.ServiceProvider.GetRequiredService<IContentStore>().FindAsync("page", "native-centered-overlay", Ct))!;
            AssertNativeOverlay(importedPage.Body);
        }

        // —— 步骤：WXR 导出照 WordPress：样板是 wp_block，引用是自闭合的 wp:block，不同步的写 wp_pattern_sync_status ——
        var wxr = (await ApiClient.GetAsync(site, "/api/v1/admin/export", users.Admin, cancellationToken: Ct)).Body;
        Assert.Contains("<wp:post_type><![CDATA[wp_block]]></wp:post_type>", wxr, StringComparison.Ordinal);
        Assert.Contains($"<!-- wp:block {{\"ref\":{footer}}} /-->", wxr, StringComparison.Ordinal);
        Assert.Contains("<category domain=\"wp_pattern_category\" nicename=\"faq\"><![CDATA[常见问题]]></category>", wxr, StringComparison.Ordinal);
        Assert.Contains("<wp:meta_key><![CDATA[wp_pattern_sync_status]]></wp:meta_key>", wxr, StringComparison.Ordinal);
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace contentNamespace = "http://purl.org/rss/1.0/modules/content/";
        var exportedNative = XDocument.Parse(wxr).Descendants("item").Single(item => item.Element(wp + "post_name")?.Value == "native-centered-overlay").Element(contentNamespace + "encoded")!.Value;
        Assert.Contains("<!-- wp:site-logo", exportedNative, StringComparison.Ordinal);
        Assert.Contains("\"border\":{\"top\":", exportedNative, StringComparison.Ordinal);
        AssertNativeOverlay(new HtmlBlockConverter().Convert(exportedNative));

        static void AssertNativeOverlay(BlockTree tree)
        {
            var blocks = tree.Flatten().ToArray();
            Assert.DoesNotContain(blocks, static block => block.Type is "core/html" or "core/freeform" || block.NeedsReview);
            var logo = Assert.Single(blocks, static block => block.Type == "core/site-logo");
            Assert.Equal(80, logo.GetInt32("width"));
            Assert.False(logo.GetBoolean("isLink", true));
            Assert.Equal("center", logo.GetString("align"));
            Assert.True(logo.GetString("style") == "rounded" || logo.GetString("className") == "is-style-rounded");
            var cta = Assert.Single(blocks, static block => block.Attrs is { } attrs && attrs.TryGetProperty("borderTop", out _));
            Assert.Equal("1px", cta.Attrs!.Value.GetProperty("borderTop").GetProperty("width").GetString());
            Assert.Equal("#eeeeee", cta.Attrs.Value.GetProperty("borderTop").GetProperty("color").GetString());
            Assert.Equal("60", cta.GetString("paddingTop"));
            var buttons = blocks.Where(static block => block.Type == "core/button").ToArray();
            Assert.Equal(2, buttons.Length);
            Assert.All(buttons, static button => Assert.True(string.IsNullOrEmpty(button.GetString("url"))));
            Assert.True(string.IsNullOrEmpty(buttons[1].GetString("text")));
            Assert.Contains("<a href=\"#\">了解更多</a>", Assert.Single(blocks, static block => block.Type == "core/paragraph").GetString("text"), StringComparison.Ordinal);
        }

        async Task UpdateAsync(long id, Func<Content, ContentDraft> change)
        {
            await using var scope = site.CreateScope();
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var result = await contents.SaveAsync(change((await contents.GetAsync(id, Ct))!), Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
        }
    }

    /// <summary>本机 WordPress 参考站 zh_CN 原生 navigation-overlay-centered-with-extras.php 的返回内容。</summary>
    private const string NativeCenteredOverlay = """
        <!-- wp:group {"metadata":{"name":"导航覆盖层"},"style":{"spacing":{"padding":{"right":"var:preset|spacing|40","left":"var:preset|spacing|40","top":"var:preset|spacing|40","bottom":"var:preset|spacing|40"}},"dimensions":{"minHeight":"100vh"},"elements":{"link":{"color":{"text":"var:preset|color|black"}}}},"backgroundColor":"white","textColor":"black","layout":{"type":"default"}} -->
        <div class="wp-block-group has-black-color has-white-background-color has-text-color has-background has-link-color" style="min-height:100vh;padding-top:var(--wp--preset--spacing--40);padding-right:var(--wp--preset--spacing--40);padding-bottom:var(--wp--preset--spacing--40);padding-left:var(--wp--preset--spacing--40)"><!-- wp:group {"align":"wide","layout":{"type":"flex","flexWrap":"nowrap","justifyContent":"right"}} -->
        <div class="wp-block-group alignwide"><!-- wp:navigation-overlay-close /--></div>
        <!-- /wp:group -->

        <!-- wp:group {"align":"wide","layout":{"type":"constrained"}} -->
        <div class="wp-block-group alignwide"><!-- wp:site-logo {"width":80,"isLink":false,"align":"center","className":"is-style-rounded"} /-->

        <!-- wp:site-title {"textAlign":"center","fontSize":"large"} /-->

        <!-- wp:site-tagline {"textAlign":"center","fontSize":"medium"} /-->

        <!-- wp:group {"style":{"spacing":{"padding":{"top":"var:preset|spacing|50","bottom":"var:preset|spacing|50"}}},"layout":{"type":"constrained"}} -->
        <div class="wp-block-group" style="padding-top:var(--wp--preset--spacing--50);padding-bottom:var(--wp--preset--spacing--50)"><!-- wp:navigation {"overlayMenu":"never","style":{"typography":{"textTransform":"uppercase"}},"fontSize":"x-large","layout":{"type":"flex","orientation":"vertical","justifyContent":"center"}} /--></div>
        <!-- /wp:group -->

        <!-- wp:group {"align":"full","style":{"border":{"top":{"color":"#eeeeee","width":"1px"}},"spacing":{"padding":{"top":"var:preset|spacing|60","bottom":"var:preset|spacing|60"}}},"layout":{"type":"constrained"}} -->
        <div class="wp-block-group alignfull" style="border-top-color:#eeeeee;border-top-width:1px;padding-top:var(--wp--preset--spacing--60);padding-bottom:var(--wp--preset--spacing--60)"><!-- wp:paragraph {"style":{"typography":{"textAlign":"center"}}} -->
        <p class="has-text-align-center">了解我们如何帮助您的业务。 <a href="#">了解更多</a></p>
        <!-- /wp:paragraph -->

        <!-- wp:buttons {"layout":{"type":"flex","justifyContent":"center"}} -->
        <div class="wp-block-buttons"><!-- wp:button {"style":{"typography":{"textTransform":"uppercase"}}} -->
        <div class="wp-block-button"><a class="wp-block-button__link wp-element-button" style="text-transform:uppercase">立即开始！</a></div>
        <!-- /wp:button -->

        <!-- wp:button -->
        <div class="wp-block-button"><a class="wp-block-button__link wp-element-button"></a></div>
        <!-- /wp:button --></div>
        <!-- /wp:buttons --></div>
        <!-- /wp:group --></div>
        <!-- /wp:group --></div>
        <!-- /wp:group -->
        """;

    private static BlockTree Tree(string blocks) => BlockTree.Parse($$"""{"v":1,"blocks":{{blocks}}}""");

    /// <summary>一段文字加一个同步样板引用。</summary>
    private static BlockTree TextAndRef(string text, long id) => new()
    {
        Blocks = [BlockTree.Paragraph(text), new Block { Type = PatternContent.RefBlock, Attrs = JsonSerializer.SerializeToElement(new Dictionary<string, long> { ["ref"] = id }) }],
    };

    /// <summary>登记一个只给文章用的样板与它的分类；重名与冒充用户样板的登记被拒。</summary>
    public sealed class PatternSamplePlugin : Plugin
    {
        /// <summary>被拒的登记（标题）。</summary>
        public static List<string> Refused { get; } = [];

        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            Refused.Clear();
            shell.Patterns.AddCategory(new BlockPatternCategory("pricing", "价格表"));
            shell.Patterns.Add(new BlockPattern { Name = "samples/pricing", Title = "价格表", Categories = ["pricing"], ContentTypes = ["post"], Content = Tree("""[{"type":"core/heading","attrs":{"text":"价格"}}]""") });
            foreach (var (name, title) in new[] { ("samples/pricing", "重复"), ("user/1", "冒充") })
            {
                try
                {
                    shell.Patterns.Add(new BlockPattern { Name = name, Title = title, Content = BlockTree.Empty });
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    Refused.Add(title);
                }
            }
        }
    }
}
