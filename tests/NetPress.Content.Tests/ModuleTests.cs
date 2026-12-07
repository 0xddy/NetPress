using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Comments;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Feeds;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Modules.Sitemaps;
using NetPress.Plugins.SeoTools;
using NetPress.Rendering;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>
/// 三个内置模块的端到端测试：SEO（头部 meta 与 JSON-LD、搜索引擎可见性、设置）；Feeds（头部链接、文章和评论的 RSS / Atom、术语归档的 feed、设置）与
/// Sitemaps（robots.txt、索引与分页、可见性关掉后只出 Disallow）一起启用，普通页面照常。
/// </summary>
public sealed class ModuleTests
{
    private const string SiteName = "模块站";
    private const string BaseUrl = "https://example.test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SEO头部分享卡片搜索引擎可见性与设置()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin)], cancellationToken: Ct);
        await SeedAsync(site);

        // —— 步骤：默认多域名模式下，SEO 输出跟随当前请求域名；关闭后回退固定主域名 ——
        var mirrorHeaders = ApiClient.Headers(("Host", "mirror.example.test"));
        var mirrorFront = (await site.SendAsync(new TestRequest("/") { Headers = mirrorHeaders }, Ct)).Body;
        Assert.Contains("<meta property=\"og:url\" content=\"http://mirror.example.test/\">", mirrorFront, StringComparison.Ordinal);
        var mirrorPost = (await site.SendAsync(new TestRequest("/hello-world") { Headers = mirrorHeaders }, Ct)).Body;
        Assert.Contains("<meta property=\"og:url\" content=\"http://mirror.example.test/hello-world\">", mirrorPost, StringComparison.Ordinal);

        await SetUrlFromRequestAsync(site, false);

        // —— 步骤：首页出 WebSite 结构化数据、单页出 Article，搜索与 404 出 robots noindex ——
        var front = (await site.SendAsync("/", Ct)).Body;
        Assert.Contains($"<meta property=\"og:site_name\" content=\"{SiteName}\">", front, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:type\" content=\"website\">", front, StringComparison.Ordinal);
        Assert.Contains($"<meta property=\"og:url\" content=\"{BaseUrl}/\">", front, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:locale\" content=\"zh_CN\">", front, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"twitter:card\" content=\"summary\">", front, StringComparison.Ordinal);
        Assert.Contains("<script type=\"application/ld+json\">", front, StringComparison.Ordinal);
        Assert.Contains("\"@type\":\"WebSite\"", front, StringComparison.Ordinal);
        Assert.Contains("\"potentialAction\"", front, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"robots\"", front, StringComparison.Ordinal);

        // 核心先出 canonical，模块的片段接在 {% head %} 末尾
        var canonical = front.IndexOf("<link rel=\"canonical\"", StringComparison.Ordinal);
        Assert.True(canonical >= 0 && canonical < front.IndexOf("<meta property=\"og:site_name\"", StringComparison.Ordinal), "SEO 片段应排在 canonical 之后");

        var post = (await site.SendAsync("/hello-world", Ct)).Body;
        Assert.Contains("<meta property=\"og:type\" content=\"article\">", post, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:title\" content=\"Hello World\">", post, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:description\" content=\"第一篇摘要\">", post, StringComparison.Ordinal);
        Assert.Contains($"<meta property=\"og:url\" content=\"{BaseUrl}/hello-world\">", post, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"article:published_time\" content=\"2025-12-31T00:00:00", post, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"article:modified_time\" content=\"", post, StringComparison.Ordinal);
        Assert.Contains("\"@type\":\"Article\"", post, StringComparison.Ordinal);
        Assert.Contains("\"author\":{\"@type\":\"Person\",\"name\":\"Alice\"", post, StringComparison.Ordinal);
        Assert.Contains("\"publisher\":{\"@type\":\"Organization\"", post, StringComparison.Ordinal);

        Assert.Contains("<meta name=\"robots\" content=\"noindex,follow\">", (await site.SendAsync("/search?q=x", Ct)).Body, StringComparison.Ordinal);

        var missing = await site.SendAsync("/nope", Ct);
        Assert.Equal(404, missing.StatusCode);
        Assert.Contains("<meta name=\"robots\" content=\"noindex,follow\">", missing.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("og:title", missing.Body, StringComparison.Ordinal);

        // —— 步骤：「阅读」设置关掉可见性，整站 noindex,nofollow 盖掉按页面类型的 noindex,follow；分享卡片照旧；打开又回到原来的规则 ——
        await SaveVisibilityAsync(site, false);

        const string NoIndex = "<meta name=\"robots\" content=\"noindex,nofollow\">";
        Assert.Contains(NoIndex, (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        Assert.Contains(NoIndex, (await site.SendAsync("/category/tech", Ct)).Body, StringComparison.Ordinal);
        var hidden = (await site.SendAsync("/hello-world", Ct)).Body;
        Assert.Contains(NoIndex, hidden, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:type\" content=\"article\">", hidden, StringComparison.Ordinal);

        var hiddenMissing = await site.SendAsync("/nope", Ct);
        Assert.Equal(404, hiddenMissing.StatusCode);
        Assert.Contains(NoIndex, hiddenMissing.Body, StringComparison.Ordinal);

        // 搜索页本来就 noindex,follow：换成 noindex,nofollow，只出一条
        var search = (await site.SendAsync("/search?q=x", Ct)).Body;
        Assert.Contains(NoIndex, search, StringComparison.Ordinal);
        Assert.DoesNotContain("content=\"noindex,follow\"", search, StringComparison.Ordinal);
        Assert.Equal(1, Count(search, "name=\"robots\""));

        await SaveVisibilityAsync(site, true);
        Assert.DoesNotContain("name=\"robots\"", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"robots\" content=\"noindex,follow\">", (await site.SendAsync("/search?q=x", Ct)).Body, StringComparison.Ordinal);

        // —— 步骤：设置能改默认分享图与 Twitter 账号，关掉搜索页的 noindex ——
        await using (var scope = site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingStore>().SaveAsync(
                SeoSettings.Key,
                Element("""{ "noIndexSearch": false, "twitterSite": "@np", "defaultImage": "/img/default.png" }"""),
                cancellationToken: Ct);
        }

        Assert.DoesNotContain("name=\"robots\"", (await site.SendAsync("/search?q=x", Ct)).Body, StringComparison.Ordinal);
        var tuned = (await site.SendAsync("/", Ct)).Body;
        Assert.Contains("<meta name=\"twitter:site\" content=\"@np\">", tuned, StringComparison.Ordinal);
        Assert.Contains($"<meta property=\"og:image\" content=\"{BaseUrl}/img/default.png\">", tuned, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"twitter:card\" content=\"summary_large_image\">", tuned, StringComparison.Ordinal);

        // —— 步骤：内置搜索模块（netpress.search）存在目录时，启用/停用真实控制 /search、/?s= 与 /api/v1/search ——
        var searchEntry = new NetPress.Kernel.Plugins.TypePluginSource.Entry(
            typeof(SearchModuleStub),
            new NetPress.Plugins.PluginManifest
            {
                Id = "netpress.search",
                Name = "搜索",
                Version = "0.0.0",
                Assembly = typeof(SearchModuleStub).Assembly.GetName().Name + ".dll",
            });
        Assert.True((await site.ReloadAsync([typeof(PostsPlugin), typeof(SeoPlugin), typeof(ApiPlugin), searchEntry], Ct)).Succeeded);
        Assert.Equal(200, (await site.SendAsync("/search?q=Hello", Ct)).StatusCode);
        Assert.Equal(200, (await site.SendAsync("/?s=Hello", Ct)).StatusCode);
        Assert.Equal(200, (await ApiClient.GetAsync(site, "/api/v1/search?q=Hello", cancellationToken: Ct)).StatusCode);

        // 从启用列表移除 netpress.search（但仍在目录中）：三处公开搜索入口同时返回 404。
        Assert.True((await site.ReloadAsync([typeof(PostsPlugin), typeof(SeoPlugin), typeof(ApiPlugin)], Ct)).Succeeded);
        Assert.Equal(404, (await site.SendAsync("/search?q=Hello", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/?s=Hello", Ct)).StatusCode);
        Assert.Equal(404, (await ApiClient.GetAsync(site, "/api/v1/search?q=Hello", cancellationToken: Ct)).StatusCode);

        // —— 步骤：RenderHooks.MetadataDefaults 在内置 netpress.seo 之前微调描述与标题，锁定摘要不可泄漏，且被 netpress.seo-tools 接管时互斥不重复 ——
        await using (var lockScope = site.CreateScope())
        {
            var terms = lockScope.ServiceProvider.GetRequiredService<ITermStore>();
            var techTerm = (await terms.FindAsync(PostsPlugin.CategoryTaxonomy, "tech", Ct))!;
            await terms.SaveAsync(techTerm.ToDraft() with { Description = "技术分类原始描述" }, Ct);
            await lockScope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft(PostsPlugin.PostType)
            {
                Title = "Locked Post",
                Slug = "locked-post",
                Status = ContentStatus.Published,
                PublishedAt = new DateTimeOffset(2025, 12, 28, 0, 0, 0, TimeSpan.Zero),
                Excerpt = "绝密锁文摘要",
                Password = "locked-password",
                Body = BlockTree.FromText("受保护正文"),
            }, Ct);
        }

        Assert.True((await site.ReloadAsync([typeof(PostsPlugin), typeof(SeoPlugin), typeof(MetadataDefaultsStub), searchEntry], Ct)).Succeeded);
        var defaultedFront = (await site.SendAsync("/", Ct)).Body;
        Assert.Equal(1, Count(defaultedFront, "name=\"description\""));
        Assert.Contains("<meta name=\"description\" content=\"前置钩子首页描述\">", defaultedFront, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:description\" content=\"前置钩子首页描述\">", defaultedFront, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:title\" content=\"前置钩子首页标题\">", defaultedFront, StringComparison.Ordinal);
        const string ldStart = "<script type=\"application/ld+json\">";
        var ldIndex = defaultedFront.IndexOf(ldStart, StringComparison.Ordinal);
        Assert.True(ldIndex >= 0);
        var ldEnd = defaultedFront.IndexOf("</script>", ldIndex + ldStart.Length, StringComparison.Ordinal);
        using (var ldDoc = JsonDocument.Parse(defaultedFront[(ldIndex + ldStart.Length)..ldEnd]))
        {
            Assert.Equal("WebSite", ldDoc.RootElement.GetProperty("@type").GetString());
            Assert.Equal("前置钩子首页描述", ldDoc.RootElement.GetProperty("description").GetString());
        }

        var lockedPost = (await site.SendAsync("/locked-post", Ct)).Body;
        Assert.DoesNotContain("绝密锁文摘要", lockedPost, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"description\"", lockedPost, StringComparison.Ordinal);
        Assert.DoesNotContain("property=\"og:description\"", lockedPost, StringComparison.Ordinal);

        var longPostTitle = new string('标', 210);
        var filteredPost = (await site.SendAsync("/second-post", Ct)).Body;
        Assert.Contains($"<title>{longPostTitle}</title>", filteredPost, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"description\" content=\"自定义文章描述\">", filteredPost, StringComparison.Ordinal);
        Assert.Contains($"<link rel=\"canonical\" href=\"{BaseUrl}/custom-second\">", filteredPost, StringComparison.Ordinal);
        Assert.Contains($"<meta property=\"og:title\" content=\"{longPostTitle}\">", filteredPost, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:description\" content=\"自定义文章描述\">", filteredPost, StringComparison.Ordinal);
        Assert.Contains($"<meta property=\"og:url\" content=\"{BaseUrl}/custom-second\">", filteredPost, StringComparison.Ordinal);
        var postLdIndex = filteredPost.IndexOf(ldStart, StringComparison.Ordinal);
        Assert.True(postLdIndex >= 0);
        var postLdEnd = filteredPost.IndexOf("</script>", postLdIndex + ldStart.Length, StringComparison.Ordinal);
        using (var postLdDoc = JsonDocument.Parse(filteredPost[(postLdIndex + ldStart.Length)..postLdEnd]))
        {
            Assert.Equal(longPostTitle, postLdDoc.RootElement.GetProperty("headline").GetString());
            Assert.Equal("自定义文章描述", postLdDoc.RootElement.GetProperty("description").GetString());
            Assert.Equal(BaseUrl + "/custom-second", postLdDoc.RootElement.GetProperty("url").GetString());
        }

        Assert.True((await site.ReloadAsync([typeof(PostsPlugin), typeof(SeoPlugin), typeof(LockedTakeoverStub)], Ct)).Succeeded);
        var lockedTakeover = (await site.SendAsync("/locked-post", Ct)).Body;
        Assert.DoesNotContain("绝密锁文摘要", lockedTakeover, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"description\"", lockedTakeover, StringComparison.Ordinal);
        Assert.DoesNotContain("property=\"og:description\"", lockedTakeover, StringComparison.Ordinal);

        Assert.True((await site.ReloadAsync([typeof(PostsPlugin), typeof(SeoPlugin), typeof(MetadataDefaultsStub), searchEntry], Ct)).Succeeded);

        var filteredTerm = (await site.SendAsync("/category/tech", Ct)).Body;
        Assert.Contains("<meta name=\"description\" content=\"站点副标题\">", filteredTerm, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:description\" content=\"站点副标题\">", filteredTerm, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:title\" content=\"自定义分类标题\">", filteredTerm, StringComparison.Ordinal);
        var termLdIndex = filteredTerm.IndexOf(ldStart, StringComparison.Ordinal);
        Assert.True(termLdIndex >= 0);
        var termLdEnd = filteredTerm.IndexOf("</script>", termLdIndex + ldStart.Length, StringComparison.Ordinal);
        using (var termLdDoc = JsonDocument.Parse(filteredTerm[(termLdIndex + ldStart.Length)..termLdEnd]))
        {
            Assert.Equal("CollectionPage", termLdDoc.RootElement.GetProperty("@type").GetString());
            Assert.Equal("自定义分类标题", termLdDoc.RootElement.GetProperty("name").GetString());
        }

        var whitespaceSearchResponse = await site.SendAsync("/search?q=whitespace", Ct);
        Assert.Equal(200, whitespaceSearchResponse.StatusCode);
        var whitespaceSearch = whitespaceSearchResponse.Body;
        Assert.Contains("<meta property=\"og:title\" content=\"自定义搜索标题\">", whitespaceSearch, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"description\"", whitespaceSearch, StringComparison.Ordinal);
        Assert.DoesNotContain("property=\"og:description\"", whitespaceSearch, StringComparison.Ordinal);
        Assert.DoesNotContain("rel=\"canonical\"", whitespaceSearch, StringComparison.Ordinal);

        var blankTitlePost = (await site.SendAsync("/third-post", Ct)).Body;
        Assert.Contains($"<title>Third Post · {SiteName}</title>", blankTitlePost, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:title\" content=\"Third Post\">", blankTitlePost, StringComparison.Ordinal);

        Assert.True((await site.ReloadAsync([
            typeof(PostsPlugin),
            typeof(SeoPlugin),
            typeof(MetadataDefaultsStub),
            new(typeof(SeoToolsPlugin), Origin: PluginOrigin.Development),
        ], Ct)).Succeeded);
        await using (var seoScope = site.CreateScope())
        {
            await seoScope.ServiceProvider.GetRequiredService<ISettingStore>().SaveAsync(
                "netpress.seo-tools",
                Element("""{ "home": { "description": "SeoTools 首页描述" } }"""),
                cancellationToken: Ct);
        }

        var seoToolsFront = (await site.SendAsync("/", Ct)).Body;
        Assert.Equal(1, Count(seoToolsFront, "name=\"description\""));
        Assert.Contains("<meta name=\"description\" content=\"SeoTools 首页描述\">", seoToolsFront, StringComparison.Ordinal);
        Assert.DoesNotContain("前置钩子首页描述", seoToolsFront, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Feed站点地图robots与可见性且不影响普通页面()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin), typeof(FeedsPlugin), typeof(SitemapsPlugin)], cancellationToken: Ct);
        var (openPostId, closedPostId) = await SeedAsync(site);

        // 默认多域名模式下，robots.txt、站点地图与 Feed 跟随请求 Host。
        var mirrorHeaders = ApiClient.Headers(("Host", "mirror.example.test"));
        Assert.Contains("Sitemap: http://mirror.example.test/sitemap.xml", (await site.SendAsync(new TestRequest("/robots.txt") { Headers = mirrorHeaders }, Ct)).Body, StringComparison.Ordinal);
        Assert.Contains("<loc>http://mirror.example.test/sitemap-post.xml</loc>", (await site.SendAsync(new TestRequest("/sitemap.xml") { Headers = mirrorHeaders }, Ct)).Body, StringComparison.Ordinal);
        var mirrorFeed = (await site.SendAsync(new TestRequest("/feed") { Headers = mirrorHeaders }, Ct)).Body;
        Assert.Contains("<atom:link href=\"http://mirror.example.test/feed\" rel=\"self\"", mirrorFeed, StringComparison.Ordinal);
        Assert.Contains("<guid isPermaLink=\"true\">http://mirror.example.test/hello-world</guid>", mirrorFeed, StringComparison.Ordinal);

        await SetUrlFromRequestAsync(site, false);
        await VerifyCommentFeedsAsync(site, openPostId, closedPostId);

        // —— 步骤：首页发现文章和评论订阅，术语归档再加一条本列表的订阅 ——
        var front = (await site.SendAsync("/", Ct)).Body;
        Assert.Contains($"<link rel=\"alternate\" type=\"application/rss+xml\" title=\"{SiteName} &#187; Feed\" href=\"/feed\">", front, StringComparison.Ordinal);
        Assert.Contains("href=\"/comments/feed\">", front, StringComparison.Ordinal);
        Assert.Equal(2, Count(front, "type=\"application/rss+xml\""));

        var archive = (await site.SendAsync("/category/tech", Ct)).Body;
        Assert.Contains("href=\"/feed\">", archive, StringComparison.Ordinal);
        Assert.Contains("href=\"/comments/feed\">", archive, StringComparison.Ordinal);
        Assert.Contains("href=\"/category/tech/feed\">", archive, StringComparison.Ordinal);
        Assert.Equal(3, Count(archive, "type=\"application/rss+xml\""));

        // 分项日期、紧凑日期和固定链接都要发现对应范围的订阅，并在订阅正文里保留同一地址。
        foreach (var (archivePath, feedPath, count) in new[]
        {
            ("/?year=2025&monthnum=12", "/feed?year=2025&monthnum=12", 3),
            ("/?year=2025&monthnum=12&day=31", "/feed?year=2025&monthnum=12&day=31", 1),
            ("/?m=20251231", "/feed?m=20251231", 1),
            ("/2025/12/31", "/2025/12/31/feed", 1),
        })
        {
            var dated = await site.SendAsync(archivePath, Ct);
            Assert.Contains($"href=\"{System.Net.WebUtility.HtmlEncode(feedPath)}\">", dated.Body, StringComparison.Ordinal);
            var feed = XDocument.Parse((await site.SendAsync(feedPath, Ct)).Body);
            XNamespace atomNs = "http://www.w3.org/2005/Atom";
            Assert.Equal(BaseUrl + feedPath, (string?)feed.Descendants(atomNs + "link").Single().Attribute("href"));
            Assert.Equal(count, feed.Descendants("item").Count());
        }

        // —— 步骤：/feed 出 RSS 2.0、/feed/atom 出 Atom 1.0，只含已发布内容；术语归档加 /feed 出该列表的 feed；设置能改条数与全文 ——
        var rss = await site.SendAsync("/feed", Ct);
        Assert.Equal(200, rss.StatusCode);
        Assert.StartsWith("application/rss+xml", rss.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Equal("public,max-age=300", rss.Headers.CacheControl.ToString());
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", rss.Body, StringComparison.Ordinal);
        Assert.Contains("<rss version=\"2.0\"", rss.Body, StringComparison.Ordinal);
        Assert.Contains($"<title>{SiteName}</title>", rss.Body, StringComparison.Ordinal);
        Assert.Contains($"<atom:link href=\"{BaseUrl}/feed\" rel=\"self\"", rss.Body, StringComparison.Ordinal);
        Assert.Equal(3, Count(rss.Body, "<item>"));
        Assert.DoesNotContain("Draft Post", rss.Body, StringComparison.Ordinal);
        Assert.Contains($"<guid isPermaLink=\"true\">{BaseUrl}/hello-world</guid>", rss.Body, StringComparison.Ordinal);
        Assert.Contains("<dc:creator>Alice</dc:creator>", rss.Body, StringComparison.Ordinal);
        Assert.Contains("<category>技术</category>", rss.Body, StringComparison.Ordinal);
        Assert.Contains("<description>第一篇摘要</description>", rss.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<content:encoded>", rss.Body, StringComparison.Ordinal);

        var atom = await site.SendAsync("/feed/atom", Ct);
        Assert.Equal(200, atom.StatusCode);
        Assert.StartsWith("application/atom+xml", atom.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains("<feed xml:lang=\"zh-CN\" xmlns=\"http://www.w3.org/2005/Atom\">", atom.Body, StringComparison.Ordinal);
        Assert.Equal(3, Count(atom.Body, "<entry>"));
        Assert.Contains($"<id>{BaseUrl}/hello-world</id>", atom.Body, StringComparison.Ordinal);
        Assert.Contains("<summary>第一篇摘要</summary>", atom.Body, StringComparison.Ordinal);

        var term = await site.SendAsync("/category/tech/feed", Ct);
        Assert.Equal(200, term.StatusCode);
        Assert.Contains($"<title>{SiteName} » 技术</title>", term.Body, StringComparison.Ordinal);
        Assert.Equal(1, Count(term.Body, "<item>"));
        Assert.Contains("Hello World", term.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Second Post", term.Body, StringComparison.Ordinal);

        // 前缀不是列表页：照常 404
        Assert.Equal(404, (await site.SendAsync("/nope/feed", Ct)).StatusCode);

        await using (var scope = site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingStore>().SaveAsync(
                FeedSettings.Key,
                Element("""{ "itemCount": 2, "fullText": true }"""),
                cancellationToken: Ct);
        }

        var full = await site.SendAsync("/feed", Ct);
        Assert.Equal(2, Count(full.Body, "<item>"));
        Assert.Contains("<content:encoded>", full.Body, StringComparison.Ordinal);
        Assert.Contains("&lt;p&gt;你好，世界&lt;/p&gt;", full.Body, StringComparison.Ordinal);

        // 批量固定链接解析器（%category% + %author%）输出必须与逐条 PermalinkFor 完全一致。
        await using (var batchScope = site.CreateScope())
        {
            var settingsStore = batchScope.ServiceProvider.GetRequiredService<ISettingStore>();
            var permalinks = batchScope.ServiceProvider.GetRequiredService<PermalinkSettingsProvider>();
            await settingsStore.SaveAsync(PermalinkSettings.Key, PermalinkSettingsProvider.ToJson(new PermalinkSettings("/%category%/%author%/%postname%/", null, null)), cancellationToken: Ct);
            await permalinks.RefreshAsync(Ct);
            var batchContents = (await batchScope.ServiceProvider.GetRequiredService<IContentStore>().QueryAsync(new ContentQuery { Types = [PostsPlugin.PostType], Statuses = [ContentStatus.Published], PageSize = 20 }, Ct)).Items;
            var router = batchScope.ServiceProvider.GetRequiredService<NetPress.Routing.IPermalinkRouter>();
            var batchRouter = Assert.IsAssignableFrom<NetPress.Routing.IBatchPermalinkRouter>(router);
            var expectedUrls = batchContents.Select(router.PermalinkFor).ToArray();
            var batchUrls = await batchRouter.PermalinkForBatchAsync(batchContents, Ct);
            Assert.Equal(expectedUrls, batchUrls);
            Assert.Contains(batchUrls, static url => url is not null && url.Contains("/tech/alice/hello-world/", StringComparison.Ordinal));
            await settingsStore.SaveAsync(PermalinkSettings.Key, PermalinkSettingsProvider.ToJson(new PermalinkSettings(null, null, null)), cancellationToken: Ct);
            await permalinks.RefreshAsync(Ct);
        }

        // —— 步骤：robots.txt 指向索引；索引列出每种公开类型与每个公开分类法；类型地图第 1 页带首页；未知类型与空页 404 ——
        var robots = await site.SendAsync("/robots.txt", Ct);
        Assert.Equal(200, robots.StatusCode);
        Assert.StartsWith("text/plain", robots.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains("Disallow: /api/", robots.Body, StringComparison.Ordinal);
        Assert.Contains("Disallow: /account/", robots.Body, StringComparison.Ordinal);
        Assert.Contains($"Sitemap: {BaseUrl}/sitemap.xml", robots.Body, StringComparison.Ordinal);

        var index = await site.SendAsync("/sitemap.xml", Ct);
        Assert.Equal(200, index.StatusCode);
        Assert.StartsWith("application/xml", index.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Equal("public,max-age=600", index.Headers.CacheControl.ToString());
        Assert.Contains("<sitemapindex", index.Body, StringComparison.Ordinal);
        Assert.Contains($"<loc>{BaseUrl}/sitemap-post.xml</loc>", index.Body, StringComparison.Ordinal);
        Assert.Contains($"<loc>{BaseUrl}/sitemap-page.xml</loc>", index.Body, StringComparison.Ordinal);
        Assert.Contains($"<loc>{BaseUrl}/sitemap-tax-category.xml</loc>", index.Body, StringComparison.Ordinal);
        Assert.Contains($"<loc>{BaseUrl}/sitemap-tax-tag.xml</loc>", index.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("/sitemap-post-2.xml", index.Body, StringComparison.Ordinal);

        var posts = await site.SendAsync("/sitemap-post.xml", Ct);
        Assert.Equal(200, posts.StatusCode);
        Assert.Contains("<urlset", posts.Body, StringComparison.Ordinal);

        // 第一种公开类型的第 1 页带首页，排在最前
        Assert.StartsWith($"{BaseUrl}/</loc>", posts.Body[(posts.Body.IndexOf("<loc>", StringComparison.Ordinal) + 5)..], StringComparison.Ordinal);
        Assert.Contains($"<loc>{BaseUrl}/hello-world</loc><lastmod>", posts.Body, StringComparison.Ordinal);
        Assert.Contains($"<loc>{BaseUrl}/second-post</loc>", posts.Body, StringComparison.Ordinal);
        Assert.Contains($"<loc>{BaseUrl}/third-post</loc>", posts.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("draft-post", posts.Body, StringComparison.Ordinal);
        Assert.Equal(4, Count(posts.Body, "<loc>"));

        Assert.Contains($"<loc>{BaseUrl}/category/tech</loc>", (await site.SendAsync("/sitemap-tax-category.xml", Ct)).Body, StringComparison.Ordinal);

        // 标签上没挂内容：HideEmpty 过掉
        Assert.Equal(0, Count((await site.SendAsync("/sitemap-tax-tag.xml", Ct)).Body, "<loc>"));

        Assert.Equal(404, (await site.SendAsync("/sitemap-nope.xml", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/sitemap-tax-nope.xml", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/sitemap-post-2.xml", Ct)).StatusCode);

        // 分页：202 条已发布文章 → 索引多出第 2 页，第 2 页只剩 2 条
        await using var bulkFactory = new SiteFactory();
        await using var bulk = await bulkFactory.CreateAsync([typeof(PostsPlugin), typeof(SitemapsPlugin)], cancellationToken: Ct);
        await bulk.HostServices.GetRequiredService<SiteStore>().SaveAsync(SiteName, BaseUrl, "zh-CN", "Asia/Shanghai", cancellationToken: Ct);
        await SetUrlFromRequestAsync(bulk, false);
        await using (var scope = bulk.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            for (var i = 1; i <= 202; i++)
            {
                db.Contents.Add(new ContentRecord
                {
                    Uid = Guid.CreateVersion7(),
                    Type = PostsPlugin.PostType,
                    Status = ContentStatus.Published,
                    Slug = $"bulk-{i}",
                    Title = $"批量 {i}",
                    Body = "{}",
                    Fields = "{}",
                    Locale = "zh-CN",
                    PublishedAt = new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(i),
                });
            }

            _ = await db.SaveChangesAsync(Ct);
            var postId = db.Contents.Local.First().Id;
            var tags = Enumerable.Range(1, 5001).Select(i => new TermRecord
            {
                Uid = Guid.CreateVersion7(),
                Taxonomy = PostsPlugin.TagTaxonomy,
                Name = $"标签 {i}",
                Slug = $"bulk-tag-{i}",
                Fields = "{}",
                Count = 1,
            }).ToArray();
            db.Terms.AddRange(tags);
            _ = await db.SaveChangesAsync(Ct);
            db.ContentTerms.AddRange(tags.Select(tag => new ContentTermRecord { ContentId = postId, TermId = tag.Id }));
            _ = await db.SaveChangesAsync(Ct);
        }

        var bulkIndex = (await bulk.SendAsync("/sitemap.xml", Ct)).Body;
        Assert.Contains($"<loc>{BaseUrl}/sitemap-post-2.xml</loc>", bulkIndex, StringComparison.Ordinal);
        Assert.Equal(200, Count((await bulk.SendAsync("/sitemap-post.xml", Ct)).Body, "<loc>") - 1);
        Assert.Equal(2, Count((await bulk.SendAsync("/sitemap-post-2.xml", Ct)).Body, "<loc>"));

        XNamespace sitemap = "http://www.sitemaps.org/schemas/sitemap/0.9";
        var tagMaps = XDocument.Parse(bulkIndex).Descendants(sitemap + "loc").Select(loc => new Uri(loc.Value).AbsolutePath)
            .Where(path => path.StartsWith("/sitemap-tax-tag", StringComparison.Ordinal)).ToArray();
        Assert.Equal(6, tagMaps.Length);
        Assert.Equal("/sitemap-tax-tag.xml", tagMaps[0]);
        var archives = new List<string>();
        foreach (var map in tagMaps)
        {
            var response = await bulk.SendAsync(map, Ct);
            Assert.Equal(200, response.StatusCode);
            archives.AddRange(XDocument.Parse(response.Body).Descendants(sitemap + "loc").Select(static loc => loc.Value));
        }
        Assert.Equal(5001, archives.Count);
        Assert.Equal(5001, archives.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains($"{BaseUrl}/tag/bulk-tag-5001", archives);
        Assert.Equal(404, (await bulk.SendAsync("/sitemap-tax-tag/7.xml", Ct)).StatusCode);

        // —— 步骤：照 WordPress，blog_public = 0 时 robots.txt 只有 User-agent 与 Disallow: /（不带 Sitemap 行），整套站点地图不生成（404）；打开又回来 ——
        await SaveVisibilityAsync(site, false);

        var closed = await site.SendAsync("/robots.txt", Ct);
        Assert.Equal(200, closed.StatusCode);
        Assert.StartsWith("text/plain", closed.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Equal("User-agent: *\nDisallow: /\n", closed.Body);

        Assert.Equal(404, (await site.SendAsync("/sitemap.xml", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/sitemap-post.xml", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/sitemap-tax-category.xml", Ct)).StatusCode);

        await SaveVisibilityAsync(site, true);
        Assert.Contains($"Sitemap: {BaseUrl}/sitemap.xml", (await site.SendAsync("/robots.txt", Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(200, (await site.SendAsync("/sitemap.xml", Ct)).StatusCode);

        // —— 步骤：三个模块一起启用时，普通页面照常由主题渲染，不存在的路径照常 404 ——
        var post = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(200, post.StatusCode);
        Assert.StartsWith("text/html", post.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains("<article", post.Body, StringComparison.Ordinal);
        Assert.Contains("<h1>Hello World</h1>", post.Body, StringComparison.Ordinal);
        Assert.Contains("<p>你好，世界</p>", post.Body, StringComparison.Ordinal);

        Assert.Equal(404, (await site.SendAsync("/nope", Ct)).StatusCode);
    }

    /// <summary>验证评论订阅发现、正文和状态筛选，以及单篇订阅的路径与查询别名。</summary>
    private static async Task VerifyCommentFeedsAsync(TestSite site, long openPostId, long closedPostId)
    {
        const string ApprovedBody = "公开的<strong>评论</strong>";
        const string ApprovedSummary = "公开的评论";
        const string ClosedPostComment = "关闭前的评论";
        const string PendingComment = "等待审核的评论";
        const string PrivateComment = "私密文章的评论";
        long approvedId;
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var privatePost = await contents.SaveAsync(new ContentDraft(PostsPlugin.PostType)
            {
                Title = "Private Post",
                Slug = "private-post",
                Status = ContentStatus.Private,
            }, Ct);
            Assert.False(privatePost.Vetoed, string.Join("；", privatePost.Messages));

            var comments = scope.ServiceProvider.GetRequiredService<ICommentStore>();
            approvedId = await SaveCommentAsync(comments, openPostId, CommentStatus.Approved, ApprovedBody);
            _ = await SaveCommentAsync(comments, closedPostId, CommentStatus.Approved, ClosedPostComment);
            _ = await SaveCommentAsync(comments, openPostId, CommentStatus.Pending, PendingComment);
            _ = await SaveCommentAsync(comments, privatePost.Content!.Id, CommentStatus.Approved, PrivateComment);
        }

        var open = await site.SendAsync("/hello-world", Ct);
        Assert.Contains("href=\"/hello-world/feed\">", open.Body, StringComparison.Ordinal);
        Assert.Equal(3, Count(open.Body, "type=\"application/rss+xml\""));
        var closedWithComments = await site.SendAsync("/second-post", Ct);
        Assert.Contains("href=\"/second-post/feed\">", closedWithComments.Body, StringComparison.Ordinal);
        Assert.Equal(3, Count(closedWithComments.Body, "type=\"application/rss+xml\""));
        var closedEmpty = await site.SendAsync("/third-post", Ct);
        Assert.DoesNotContain("href=\"/third-post/feed\">", closedEmpty.Body, StringComparison.Ordinal);
        Assert.Equal(2, Count(closedEmpty.Body, "type=\"application/rss+xml\""));

        XNamespace atom = "http://www.w3.org/2005/Atom";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        var stableId = $"{BaseUrl}/?p={openPostId}#comment-{approvedId}";
        var permalink = $"{BaseUrl}/hello-world#comment-{approvedId}";
        foreach (var (path, expectedCount) in new[] { ("/comments/feed", 2), ("/hello-world/feed", 1) })
        {
            var rss = await site.SendAsync(path, Ct);
            Assert.Equal(200, rss.StatusCode);
            Assert.StartsWith("application/rss+xml", rss.Headers.ContentType.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(PendingComment, rss.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(PrivateComment, rss.Body, StringComparison.Ordinal);
            var items = XDocument.Parse(rss.Body).Descendants("item").ToArray();
            Assert.Equal(expectedCount, items.Length);
            var item = Assert.Single(items, entry => entry.Element("guid")?.Value == stableId);
            Assert.Equal("false", item.Element("guid")?.Attribute("isPermaLink")?.Value);
            Assert.Equal(permalink, item.Element("link")?.Value);
            Assert.Equal(ApprovedSummary, item.Element("description")?.Value);
            Assert.Equal(ApprovedBody, item.Element(content + "encoded")?.Value);
            Assert.Equal(expectedCount == 2, items.Any(entry => entry.Element("description")?.Value == ClosedPostComment));

            var atomFeed = await site.SendAsync(path + "/atom", Ct);
            Assert.Equal(200, atomFeed.StatusCode);
            Assert.StartsWith("application/atom+xml", atomFeed.Headers.ContentType.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(PendingComment, atomFeed.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(PrivateComment, atomFeed.Body, StringComparison.Ordinal);
            var entries = XDocument.Parse(atomFeed.Body).Descendants(atom + "entry").ToArray();
            Assert.Equal(expectedCount, entries.Length);
            var entry = Assert.Single(entries, item => item.Element(atom + "id")?.Value == stableId);
            Assert.Equal(permalink, entry.Element(atom + "link")?.Attribute("href")?.Value);
            Assert.Equal(ApprovedSummary, entry.Element(atom + "summary")?.Value);
            Assert.Equal(ApprovedBody, entry.Element(atom + "content")?.Value);
            Assert.Equal(expectedCount == 2, entries.Any(item => item.Element(atom + "summary")?.Value == ClosedPostComment));
        }

        var alias = await site.SendAsync($"/?p={openPostId}&feed=rss2", Ct);
        Assert.Equal(200, alias.StatusCode);
        Assert.Equal((await site.SendAsync("/hello-world/feed", Ct)).Body, alias.Body);
        Assert.Equal(404, (await site.SendAsync("/private-post/feed", Ct)).StatusCode);
    }

    private static async Task<long> SaveCommentAsync(ICommentStore comments, long postId, string status, string body)
    {
        var saved = await comments.SaveAsync(new CommentDraft(postId)
        {
            Imported = true,
            AuthorName = "订阅读者",
            AuthorEmail = "reader@example.test",
            Status = status,
            Body = body,
        }, Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        return saved.Comment!.Id;
    }

    /// <summary>站点信息、一个作者、一个分类加一个空标签、三篇已发布文章与一篇草稿。</summary>
    private static async Task<(long OpenPostId, long ClosedPostId)> SeedAsync(TestSite site)
    {
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync(SiteName, BaseUrl, "zh-CN", "Asia/Shanghai", "站点副标题", Ct);
        await using var scope = site.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IUserDirectory>().SaveAsync(
            new UserDraft { UserName = "alice", Email = "alice@example.com", DisplayName = "Alice", Roles = [CoreRoles.Author] },
            "secret-pass-1",
            Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        var author = saved.User!;

        var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
        var tech = (await terms.SaveAsync(new TermDraft(PostsPlugin.CategoryTaxonomy) { Name = "技术", Slug = "tech" }, Ct)).Term!;
        _ = await terms.SaveAsync(new TermDraft(PostsPlugin.TagTaxonomy) { Name = "空标签", Slug = "empty" }, Ct);

        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var open = await contents.SaveAsync(new ContentDraft(PostsPlugin.PostType)
        {
            Title = "Hello World",
            Slug = "hello-world",
            Status = ContentStatus.Published,
            PublishedAt = new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero),
            Excerpt = "第一篇摘要",
            Body = BlockTree.FromText("你好，世界"),
            AuthorId = author.Id,
            CommentsOpen = true,
            Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { [PostsPlugin.CategoryTaxonomy] = [tech.Id] },
        }, Ct);
        var closed = await contents.SaveAsync(new ContentDraft(PostsPlugin.PostType)
        {
            Title = "Second Post",
            Slug = "second-post",
            Status = ContentStatus.Published,
            PublishedAt = new DateTimeOffset(2025, 12, 30, 0, 0, 0, TimeSpan.Zero),
            Excerpt = "第二篇摘要",
            AuthorId = author.Id,
            CommentsOpen = false,
        }, Ct);
        _ = await contents.SaveAsync(new ContentDraft(PostsPlugin.PostType)
        {
            Title = "Third Post",
            Slug = "third-post",
            Status = ContentStatus.Published,
            PublishedAt = new DateTimeOffset(2025, 12, 29, 0, 0, 0, TimeSpan.Zero),
            CommentsOpen = false,
        }, Ct);
        _ = await contents.SaveAsync(new ContentDraft(PostsPlugin.PostType) { Title = "Draft Post", Slug = "draft-post", Status = ContentStatus.Draft }, Ct);
        return (open.Content!.Id, closed.Content!.Id);
    }

    /// <summary>切换「多域名模式：跟随请求 Host」。</summary>
    private static async Task SetUrlFromRequestAsync(TestSite site, bool enabled)
    {
        await using var scope = site.CreateScope();
        var general = scope.ServiceProvider.GetRequiredService<IGeneralSettings>();
        await general.SaveAsync((await general.GetAsync(Ct)) with { UrlFromRequest = enabled }, Ct);
    }

    /// <summary>改「阅读」设置里的「对搜索引擎的可见性」。</summary>
    private static async Task SaveVisibilityAsync(TestSite site, bool visible)
    {
        await using var scope = site.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
        await options.SaveReadingAsync(await options.ReadingAsync(Ct) with { SearchEngineVisible = visible }, Ct);
    }

    private static JsonElement Element(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary><paramref name="value"/> 在 <paramref name="text"/> 里出现的次数（不重叠）。</summary>
    private static int Count(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private sealed class SearchModuleStub : Plugin
    {
        public override void Configure(IShellBuilder shell) => ArgumentNullException.ThrowIfNull(shell);
    }

    private sealed class MetadataDefaultsStub : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            shell.Hooks.FilterAsync(RenderHooks.MetadataDefaults, static (defaults, request, _) =>
            {
                if (request.IsFrontPage)
                {
                    return ValueTask.FromResult(defaults with { Title = "前置钩子首页标题", Description = "前置钩子首页描述", Canonical = BaseUrl + "/" });
                }

                if (request.IsSingular && request.Content?.Slug == "locked-post")
                {
                    return ValueTask.FromResult(defaults with { Description = request.Content.Excerpt });
                }

                if (request.IsSingular && request.Content?.Slug == "second-post")
                {
                    var longTitle = "  " + new string('标', 210) + "  ";
                    return ValueTask.FromResult(defaults with { Title = longTitle, Description = "自定义文章描述", Canonical = BaseUrl + "/custom-second" });
                }

                if (request.IsSingular && request.Content?.Slug == "third-post")
                {
                    return ValueTask.FromResult(defaults with { Title = "   " });
                }

                if (request.IsTermArchive && request.Term?.Slug == "tech")
                {
                    return ValueTask.FromResult(defaults with { Title = "自定义分类标题", Description = "站点副标题" });
                }

                if (request.IsSearch && request.Route.Search == "whitespace")
                {
                    return ValueTask.FromResult(defaults with { Title = "自定义搜索标题", Description = "   ", Canonical = "   " });
                }

                return ValueTask.FromResult(defaults);
            }, id: "front-defaults");
        }
    }

    private sealed class LockedTakeoverStub : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            shell.Hooks.Takeover(RenderHooks.Metadata, static (args, _) =>
            {
                if (args.Request.IsSingular && args.Request.Content?.Slug == "locked-post")
                {
                    return ValueTask.FromResult(Takeover.Handled(args.Defaults with { Description = args.Request.Content.Excerpt }));
                }

                return ValueTask.FromResult(Takeover.Unhandled<PageMetadata>());
            }, priority: HookPriority.Early, id: "locked-takeover");
        }
    }
}
