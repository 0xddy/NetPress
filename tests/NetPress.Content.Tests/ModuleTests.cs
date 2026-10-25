using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Modules.Feeds;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Modules.Sitemaps;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>三个内置模块的端到端测试：SEO（头部 meta 与 JSON-LD）、Feeds（RSS / Atom）、Sitemaps（robots.txt 与站点地图）。</summary>
public sealed class ModuleTests
{
    private const string SiteName = "模块站";
    private const string BaseUrl = "https://example.test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SEO在头部输出OpenGraph与结构化数据()
    {
        // 首页出 WebSite 结构化数据、单页出 Article，搜索与 404 出 robots noindex，设置能改默认分享图与 Twitter 账号
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin)], cancellationToken: Ct);
        await SeedAsync(site);

        var front = (await site.SendAsync("/", Ct)).Body;
        Assert.Contains($"<meta property=\"og:site_name\" content=\"{SiteName}\">", front, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:type\" content=\"website\">", front, StringComparison.Ordinal);
        Assert.Contains($"<meta property=\"og:url\" content=\"{BaseUrl}/\">", front, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:locale\" content=\"zh_CN\">", front, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"twitter:card\" content=\"summary\">", front, StringComparison.Ordinal);
        Assert.Contains("<script type=\"application/ld+json\">", front, StringComparison.Ordinal);
        Assert.Contains("\"@type\":\"WebSite\"", front, StringComparison.Ordinal);
        Assert.Contains("\"potentialAction\"", front, StringComparison.Ordinal);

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
    }

    [Fact]
    public async Task 关掉搜索引擎可见性后整站noindex()
    {
        // 「阅读」设置关掉可见性：每个前台页面都出 noindex,nofollow，盖掉按页面类型的 noindex,follow；分享卡片照旧，打开又回到原来的规则
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin)], cancellationToken: Ct);
        await SeedAsync(site);
        Assert.DoesNotContain("name=\"robots\"", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);

        await SaveVisibilityAsync(site, false);

        const string NoIndex = "<meta name=\"robots\" content=\"noindex,nofollow\">";
        Assert.Contains(NoIndex, (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        Assert.Contains(NoIndex, (await site.SendAsync("/category/tech", Ct)).Body, StringComparison.Ordinal);
        var post = (await site.SendAsync("/hello-world", Ct)).Body;
        Assert.Contains(NoIndex, post, StringComparison.Ordinal);
        Assert.Contains("<meta property=\"og:type\" content=\"article\">", post, StringComparison.Ordinal);

        var missing = await site.SendAsync("/nope", Ct);
        Assert.Equal(404, missing.StatusCode);
        Assert.Contains(NoIndex, missing.Body, StringComparison.Ordinal);

        // 搜索页本来就 noindex,follow：换成 noindex,nofollow，只出一条
        var search = (await site.SendAsync("/search?q=x", Ct)).Body;
        Assert.Contains(NoIndex, search, StringComparison.Ordinal);
        Assert.DoesNotContain("content=\"noindex,follow\"", search, StringComparison.Ordinal);
        Assert.Equal(1, Count(search, "name=\"robots\""));

        await SaveVisibilityAsync(site, true);
        Assert.DoesNotContain("name=\"robots\"", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"robots\" content=\"noindex,follow\">", (await site.SendAsync("/search?q=x", Ct)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RSS与Atom列出最新发布内容()
    {
        // /feed 出 RSS 2.0、/feed/atom 出 Atom 1.0，只含已发布内容；术语归档加 /feed 出该列表的 feed；设置能改条数与全文
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(FeedsPlugin)], cancellationToken: Ct);
        await SeedAsync(site);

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
        Assert.DoesNotContain("<content:encoded>", rss.Body, StringComparison.Ordinal);

        var atom = await site.SendAsync("/feed/atom", Ct);
        Assert.Equal(200, atom.StatusCode);
        Assert.StartsWith("application/atom+xml", atom.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains("<feed xml:lang=\"zh-CN\" xmlns=\"http://www.w3.org/2005/Atom\">", atom.Body, StringComparison.Ordinal);
        Assert.Equal(3, Count(atom.Body, "<entry>"));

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
    }

    [Fact]
    public async Task 页面头部有feed链接()
    {
        // 每页都有站点 feed 的 alternate 链接，术语归档再加一条本列表的 feed
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(FeedsPlugin)], cancellationToken: Ct);
        await SeedAsync(site);

        var front = (await site.SendAsync("/", Ct)).Body;
        Assert.Contains($"<link rel=\"alternate\" type=\"application/rss+xml\" title=\"{SiteName} &#187; Feed\" href=\"/feed\">", front, StringComparison.Ordinal);
        Assert.Equal(1, Count(front, "type=\"application/rss+xml\""));

        var archive = (await site.SendAsync("/category/tech", Ct)).Body;
        Assert.Contains("href=\"/feed\">", archive, StringComparison.Ordinal);
        Assert.Contains("href=\"/category/tech/feed\">", archive, StringComparison.Ordinal);
        Assert.Equal(2, Count(archive, "type=\"application/rss+xml\""));
    }

    [Fact]
    public async Task 站点地图索引与分页()
    {
        // robots.txt 指向索引；索引列出每种公开类型与每个公开分类法；类型地图第 1 页带首页；未知类型与空页 404
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SitemapsPlugin)], cancellationToken: Ct);
        await SeedAsync(site);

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
        }

        Assert.Contains($"<loc>{BaseUrl}/sitemap-post-2.xml</loc>", (await bulk.SendAsync("/sitemap.xml", Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(200, Count((await bulk.SendAsync("/sitemap-post.xml", Ct)).Body, "<loc>") - 1);
        Assert.Equal(2, Count((await bulk.SendAsync("/sitemap-post-2.xml", Ct)).Body, "<loc>"));
    }

    [Fact]
    public async Task 关掉搜索引擎可见性后robots只出Disallow且没有站点地图()
    {
        // 照 WordPress：blog_public = 0 时 robots.txt 只有 User-agent 与 Disallow: /（不带 Sitemap 行），整套站点地图不生成（404）
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SitemapsPlugin)], cancellationToken: Ct);
        await SeedAsync(site);
        await SaveVisibilityAsync(site, false);

        var robots = await site.SendAsync("/robots.txt", Ct);
        Assert.Equal(200, robots.StatusCode);
        Assert.StartsWith("text/plain", robots.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Equal("User-agent: *\nDisallow: /\n", robots.Body);

        Assert.Equal(404, (await site.SendAsync("/sitemap.xml", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/sitemap-post.xml", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/sitemap-tax-category.xml", Ct)).StatusCode);

        // 打开又回来
        await SaveVisibilityAsync(site, true);
        Assert.Contains($"Sitemap: {BaseUrl}/sitemap.xml", (await site.SendAsync("/robots.txt", Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(200, (await site.SendAsync("/sitemap.xml", Ct)).StatusCode);
    }

    [Fact]
    public async Task 拦截不影响普通页面()
    {
        // 三个模块一起启用时，普通页面照常由主题渲染，不存在的路径照常 404
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin), typeof(FeedsPlugin), typeof(SitemapsPlugin)], cancellationToken: Ct);
        await SeedAsync(site);

        var post = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(200, post.StatusCode);
        Assert.StartsWith("text/html", post.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.Contains("<article", post.Body, StringComparison.Ordinal);
        Assert.Contains("<h1>Hello World</h1>", post.Body, StringComparison.Ordinal);
        Assert.Contains("<p>你好，世界</p>", post.Body, StringComparison.Ordinal);

        Assert.Equal(404, (await site.SendAsync("/nope", Ct)).StatusCode);
    }

    /// <summary>站点信息、一个作者、一个分类加一个空标签、三篇已发布文章与一篇草稿。</summary>
    private static async Task SeedAsync(TestSite site)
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
        _ = await contents.SaveAsync(new ContentDraft(PostsPlugin.PostType)
        {
            Title = "Hello World",
            Slug = "hello-world",
            Status = ContentStatus.Published,
            PublishedAt = new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero),
            Excerpt = "第一篇摘要",
            Body = BlockTree.FromText("你好，世界"),
            AuthorId = author.Id,
            Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { [PostsPlugin.CategoryTaxonomy] = [tech.Id] },
        }, Ct);
        _ = await contents.SaveAsync(new ContentDraft(PostsPlugin.PostType)
        {
            Title = "Second Post",
            Slug = "second-post",
            Status = ContentStatus.Published,
            PublishedAt = new DateTimeOffset(2025, 12, 30, 0, 0, 0, TimeSpan.Zero),
            Excerpt = "第二篇摘要",
            AuthorId = author.Id,
        }, Ct);
        _ = await contents.SaveAsync(new ContentDraft(PostsPlugin.PostType)
        {
            Title = "Third Post",
            Slug = "third-post",
            Status = ContentStatus.Published,
            PublishedAt = new DateTimeOffset(2025, 12, 29, 0, 0, 0, TimeSpan.Zero),
        }, Ct);
        _ = await contents.SaveAsync(new ContentDraft(PostsPlugin.PostType) { Title = "Draft Post", Slug = "draft-post", Status = ContentStatus.Draft }, Ct);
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
}
