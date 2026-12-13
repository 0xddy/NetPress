using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin;
using NetPress.Blocks;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Modules.Feeds;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Modules.Sitemaps;
using NetPress.Plugins;
using NetPress.Plugins.SeoTools;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Testing;
using NetPress.Transfer;

namespace NetPress.Contents.Tests;

public sealed class SeoToolsScenarioTests
{
    private const string Api = "/api/netpress.seo-tools/v1";
    private const string Url = "https://seo-tools.example.test";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string BoundaryTax48 = "tax-" + new string('a', 44);
    private static readonly string BoundaryTax49 = "tax-" + new string('b', 45);
    private static readonly string BoundaryTax50 = "tax-" + new string('c', 46);

    [Fact]
    public async Task 站点SEO设置编改迁移公开输出与停用保留()
    {
        var fixtureAssembly = typeof(SeoToolsScenarioTests).Assembly.GetName().Name + ".dll";
        var earlyFixture = new TypePluginSource.Entry(typeof(EarlyTaxonomyFixturePlugin), new PluginManifest
        {
            Id = "aaa.seo-early-fixture",
            Name = "Early taxonomy fixture",
            Version = "1.0.0",
            Assembly = fixtureAssembly,
            Dependencies = new Dictionary<string, string>(StringComparer.Ordinal) { ["netpress.posts"] = "*" },
        }, PluginOrigin.Development);
        var lateFixture = new TypePluginSource.Entry(typeof(LateTaxonomyFixturePlugin), new PluginManifest
        {
            Id = "zzz.seo-late-fixture",
            Name = "Late taxonomy fixture",
            Version = "1.0.0",
            Assembly = fixtureAssembly,
            Dependencies = new Dictionary<string, string>(StringComparer.Ordinal) { ["netpress.posts"] = "*" },
        }, PluginOrigin.Development);
        TypePluginSource.Entry[] builtins = [typeof(PostsPlugin), typeof(SeoPlugin), typeof(SitemapsPlugin), typeof(FeedsPlugin), earlyFixture, lateFixture];
        TypePluginSource.Entry[] enabled = [.. builtins, new(typeof(SeoToolsPlugin), Origin: PluginOrigin.Development)];
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            enabled,
            configure: null,
            theme: null,
            themesPath: null,
            install: true,
            cancellationToken: Ct,
            hostServices: static services => services.AddSingleton<IShellPipelineContributor, RobotsHeaderPipelineStub>());
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("Test SEO", Url, "en-US", "UTC", cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Api + "/settings", users.Author, cancellationToken: Ct)).StatusCode);

        var bootstrap = await ApiClient.GetAsync(site, Api + "/bootstrap", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, bootstrap.StatusCode);
        var settings = JsonNode.Parse(bootstrap.Body)!["settings"]!.DeepClone();
        settings["setupComplete"] = true;
        settings["siteName"] = "SEO Workshop";
        settings["rssAfter"] = "Published on %%BLOGLINK%%";
        settings["verification"] = new JsonObject { ["ahrefs"] = "verification-token" };
        settings["search"]!["index"] = true;
        settings["disableSearchFeeds"] = true;
        settings["blockAdsBot"] = true;
        settings["breadcrumbPrefix"] = "You are here";
        var saved = await ApiClient.SendAsync(site, "PUT", Api + "/settings", settings, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, saved.StatusCode);
        Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "PUT", Api + "/settings", settings, users.Admin, cancellationToken: Ct)).StatusCode);

        var category = (await site.Terms.SaveAsync(new TermDraft("category") { Name = "SEO guides", Slug = "seo-guides" }, Ct)).Term!;
        var categoryIds = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { ["category"] = [category.Id] };
        var post = (await site.Content.SaveAsync(new ContentDraft("post")
        {
            Title = "Guide",
            Slug = "public-guide",
            Status = ContentStatus.Published,
            Terms = categoryIds,
            Body = new BlockTree
            {
                Blocks =
            [
                new Block { Type = "seo-tools/faq", Attrs = JsonDocument.Parse(""" {"items":[{"title":"Can it index?","text":"Yes."}]} """).RootElement.Clone() },
                new Block { Type = "seo-tools/how-to", Attrs = JsonDocument.Parse(""" {"heading":"Workshop","estimatedMinutes":90,"items":[{"title":"Prepare","text":"Read the guide","image":"/step.png","imageAlt":"The tools"}]} """).RootElement.Clone() },
                new Block { Type = "core/image", Attrs = JsonDocument.Parse(""" {"url":"/first.png","alt":"First"} """).RootElement.Clone() },
                new Block { Type = "core/image", Attrs = JsonDocument.Parse(""" {"url":"/second.png","alt":"Second"} """).RootElement.Clone() },
                new Block { Type = "core/nextpage" },
                new Block { Type = "core/paragraph", Attrs = JsonDocument.Parse(""" {"text":"Second page of the guide."} """).RootElement.Clone() },
            ]
            },
            Fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["seo_title"] = Text("A custom title %%sep%% %%sitename%%"),
                ["seo_description"] = Text("A custom description with & and <text>."),
                ["seo_focus_keyphrase"] = Text("custom"),
                ["seo_og_title"] = Text("Open Graph test"),
                ["seo_twitter_title"] = Text("X test"),
            },
        }, Ct)).Content!;
        var emptyDescription = (await site.Content.SaveAsync(new ContentDraft("post")
        {
            Title = "Unfinished metadata",
            Slug = "unfinished-metadata",
            Status = ContentStatus.Published,
            Terms = categoryIds,
        }, Ct)).Content!;
        var hidden = (await site.Content.SaveAsync(new ContentDraft("post")
        {
            Title = "Protected",
            Slug = "protected-seo",
            Status = ContentStatus.Published,
            Password = "protected-password",
            Fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["seo_description"] = Text("private SEO text") },
        }, Ct)).Content!;

        var mirrorHeaders = ApiClient.Headers(("Host", "mirror.seo.test"));
        using (var mirrorHtml = new HtmlParser().ParseDocument((await site.SendAsync(new TestRequest("/public-guide") { Headers = mirrorHeaders }, Ct)).Body))
        {
            Assert.Equal("http://mirror.seo.test/public-guide", Assert.Single(mirrorHtml.QuerySelectorAll("head link[rel=canonical]")).GetAttribute("href"));
            Assert.Equal("http://mirror.seo.test/first.png", Assert.Single(mirrorHtml.QuerySelectorAll("head meta[property='og:image']")).GetAttribute("content"));
        }
        // DisableSearchFeeds 已启用：路径后缀与 ?feed=rss2 形式的搜索订阅都必须返回 404。
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/search/feed?q=guide", Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/?s=guide&feed=rss2", Ct)).StatusCode);
        Assert.Contains("http://mirror.seo.test/public-guide", (await site.SendAsync(new TestRequest("/post-sitemap.xml") { Headers = mirrorHeaders }, Ct)).Body, StringComparison.Ordinal);
        var mirrorHead = await site.SendAsync(new TestRequest(Api + "/head?url=" + Uri.EscapeDataString("http://mirror.seo.test/public-guide")) { Headers = mirrorHeaders }, Ct);
        Assert.Equal(StatusCodes.Status200OK, mirrorHead.StatusCode);
        Assert.Equal("http://mirror.seo.test/public-guide", JsonNode.Parse(mirrorHead.Body)!["canonical"]!.GetValue<string>());

        await using (var scope = site.CreateScope())
        {
            var general = scope.ServiceProvider.GetRequiredService<NetPress.Settings.IGeneralSettings>();
            await general.SaveAsync((await general.GetAsync(Ct)) with { UrlFromRequest = false }, Ct);
        }

        using (var html = new HtmlParser().ParseDocument((await site.SendAsync("/public-guide", Ct)).Body))
        {
            Assert.Equal("A custom title - SEO Workshop", Assert.Single(html.QuerySelectorAll("head title")).TextContent);
            Assert.Equal(Url + "/public-guide", Assert.Single(html.QuerySelectorAll("head link[rel=canonical]")).GetAttribute("href"));
            Assert.Single(html.QuerySelectorAll("head meta[name=robots]"));
            Assert.Equal("Open Graph test", Assert.Single(html.QuerySelectorAll("head meta[property='og:title']")).GetAttribute("content"));
            Assert.Equal("X test", Assert.Single(html.QuerySelectorAll("head meta[name='twitter:title']")).GetAttribute("content"));
            var graph = Assert.Single(html.QuerySelectorAll("script[type='application/ld+json']")).TextContent;
            Assert.Contains("FAQPage", graph, StringComparison.Ordinal);
            Assert.Contains("Can it index?", graph, StringComparison.Ordinal);
            Assert.Contains("BreadcrumbList", graph, StringComparison.Ordinal);
            Assert.Contains("PT1H30M", graph, StringComparison.Ordinal);
            Assert.Contains(Url + "/step.png", graph, StringComparison.Ordinal);
            Assert.Equal("The tools", html.QuerySelector(".np-seo-howto img")!.GetAttribute("alt"));
            Assert.Equal("PT1H30M", html.QuerySelector(".np-seo-howto time")!.GetAttribute("datetime"));
        }
        var postMaps = await site.SendAsync("/post-sitemap.xml", Ct);
        Assert.Equal(StatusCodes.Status200OK, postMaps.StatusCode);
        Assert.Contains("public-guide", postMaps.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("protected-seo", postMaps.Body, StringComparison.Ordinal);
        Assert.Contains(Url + "/first.png", postMaps.Body, StringComparison.Ordinal);
        Assert.Contains(Url + "/second.png", postMaps.Body, StringComparison.Ordinal);
        var taxMap = await site.SendAsync("/sitemap-tax-category/1.xml", Ct);
        Assert.Equal(StatusCodes.Status200OK, taxMap.StatusCode);
        Assert.Contains("seo-guides", taxMap.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await site.SendAsync(Api + "/bootstrap", Ct)).StatusCode);
        var robots = (await site.SendAsync("/robots.txt", Ct)).Body;
        Assert.Contains("/sitemap_index.xml", robots, StringComparison.Ordinal);
        Assert.Contains("User-agent: AdsBot-Google-Mobile", robots, StringComparison.Ordinal);
        Assert.Contains("ahrefs-site-verification", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        using (var search = new HtmlParser().ParseDocument((await site.SendAsync("/search?q=guide", Ct)).Body))
        {
            Assert.Equal("noindex, follow", search.QuerySelector("head meta[name=robots]")!.GetAttribute("content"));
            Assert.Null(search.QuerySelector("head link[rel=canonical]"));
            Assert.DoesNotContain(search.QuerySelectorAll("head link[rel=alternate]"), link => link.GetAttribute("href")?.Contains("/search/feed", StringComparison.Ordinal) == true);
        }
        Assert.Equal(404, (await site.SendAsync("/search/feed?q=guide", Ct)).StatusCode);
        var pagedHead = await site.SendAsync(Api + "/head?url=" + Uri.EscapeDataString(Url + "/public-guide?page=2"), Ct);
        Assert.Equal(200, pagedHead.StatusCode);
        Assert.Equal(Url + "/public-guide?page=2", JsonNode.Parse(pagedHead.Body)!["canonical"]!.GetValue<string>());
        Assert.Equal(404, (await site.SendAsync(Api + "/head?url=" + Uri.EscapeDataString(Url + "/public-guide?page=3"), Ct)).StatusCode);
        Assert.Contains("Published on", (await site.SendAsync("/feed", Ct)).Body, StringComparison.Ordinal);
        Assert.DoesNotContain("private SEO text", (await site.SendAsync("/protected-seo", Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(404, (await site.SendAsync(Api + "/head?id=" + hidden.Id, Ct)).StatusCode);

        var listing = await ApiClient.GetAsync(site, Api + $"/bulk?type=post&taxonomy=category&term={category.Id}&status=published&field=missing-description&ids={post.Id},{emptyDescription.Id}",
            users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, listing.StatusCode);
        Assert.Equal(emptyDescription.Id, Assert.Single(ApiClient.Json(listing).GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64());
        Assert.Equal(400, (await ApiClient.GetAsync(site, Api + "/bulk?type=post&ids=bad", users.Admin, cancellationToken: Ct)).StatusCode);

        var llmsPage = (await site.Content.SaveAsync(new ContentDraft("page") { Title = "LLMS guide", Slug = "llms-guide", Status = ContentStatus.Published }, Ct)).Content!;
        var excludedPage = (await site.Content.SaveAsync(new ContentDraft("page")
        {
            Title = "LLMS excluded",
            Slug = "llms-excluded",
            Status = ContentStatus.Published,
            Fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["seo_index"] = Text("noindex") },
        }, Ct)).Content!;
        var changedSettings = JsonNode.Parse(saved.Body)!;
        changedSettings["llmsMode"] = "manual";
        changedSettings["llmsPages"] = new JsonArray(llmsPage.Id, excludedPage.Id);
        Assert.Equal(200, (await ApiClient.SendAsync(site, "PUT", Api + "/settings", changedSettings, users.Admin, cancellationToken: Ct)).StatusCode);
        var picker = ApiClient.Json(await ApiClient.GetAsync(site, Api + "/llms/pages?search=LLMS", users.Admin, cancellationToken: Ct));
        Assert.Equal(llmsPage.Id, Assert.Single(picker.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64());
        Assert.False(picker.GetProperty("selected")[1].GetProperty("eligible").GetBoolean());
        var llms = (await site.SendAsync("/llms.txt", Ct)).Body;
        Assert.Contains("/llms-guide", llms, StringComparison.Ordinal);
        Assert.Contains("/public-guide", llms, StringComparison.Ordinal);
        Assert.DoesNotContain("/llms-excluded", llms, StringComparison.Ordinal);

        var edit = new { items = new[] { new { post.Id, post.Version, SeoTitle = "A bulk title" } } };
        var bulk = await ApiClient.SendAsync(site, "POST", Api + "/bulk", edit, users.Admin, cancellationToken: Ct);
        Assert.Equal("saved", ApiClient.Json(bulk).GetProperty("items")[0].GetProperty("status").GetString());
        var stale = await ApiClient.SendAsync(site, "POST", Api + "/bulk", edit, users.Admin, cancellationToken: Ct);
        Assert.Equal("conflict", ApiClient.Json(stale).GetProperty("items")[0].GetProperty("status").GetString());

        // —— 步骤：<meta name="keywords"> 默认关闭、模板/字段优先级、多语种分隔符清洗去重、评分隔离、批量与迁移、受保护与 noindex 抑制 ——
        var tagAsmr = (await site.Terms.SaveAsync(new TermDraft("tag") { Name = "ASMR", Slug = "asmr" }, Ct)).Term!;
        var tagSleep = (await site.Terms.SaveAsync(new TermDraft("tag") { Name = "助眠", Slug = "sleep" }, Ct)).Term!;
        NetPress.Users.User authorUser;
        await using (var kwScope = site.CreateScope())
        {
            authorUser = (await kwScope.ServiceProvider.GetRequiredService<NetPress.Users.IUserDirectory>().FindByNameAsync("author", Ct))!;
            var store = kwScope.ServiceProvider.GetRequiredService<IContentStore>();
            var latestEmpty = (await store.GetAsync(emptyDescription.Id, Ct))!;
            var emptyFields = new Dictionary<string, JsonElement>(latestEmpty.Fields, StringComparer.Ordinal)
            {
                ["seo_primary_category"] = JsonSerializer.SerializeToElement(category.Id),
            };
            _ = await store.SaveAsync(latestEmpty.ToDraft() with
            {
                Fields = emptyFields,
                Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal)
                {
                    ["category"] = [category.Id],
                    ["tag"] = [tagAsmr.Id, tagSleep.Id],
                },
            }, Ct);
            var latestHidden = (await store.GetAsync(hidden.Id, Ct))!;
            var hiddenFields = new Dictionary<string, JsonElement>(latestHidden.Fields, StringComparer.Ordinal)
            {
                ["seo_keywords"] = Text("私有敏感词"),
            };
            _ = await store.SaveAsync(latestHidden.ToDraft() with { Fields = hiddenFields }, Ct);
        }

        var kwOffSettings = JsonNode.Parse((await ApiClient.GetAsync(site, Api + "/settings", users.Admin, cancellationToken: Ct)).Body)!;
        Assert.False(kwOffSettings["features"]!["metaKeywords"]!.GetValue<bool>());
        kwOffSettings["home"]!["keywords"] = "首页，ASMR、精选, asmr";
        kwOffSettings["contentTypes"]!["post"]!["keywords"] = "%%title%%, %%primary_category%%, %%tags%%";
        kwOffSettings["taxonomies"]!["category"]!["keywords"] = "%%term_title%%, 分类合集";
        kwOffSettings["author"]!["keywords"] = "%%name%%, 作者归档";
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Api + "/settings", kwOffSettings, users.Admin, cancellationToken: Ct)).StatusCode);

        using (var homeOff = new HtmlParser().ParseDocument((await site.SendAsync("/", Ct)).Body))
        {
            Assert.Empty(homeOff.QuerySelectorAll("head meta[name=keywords]"));
        }
        var headOff = JsonNode.Parse((await site.SendAsync(Api + "/head?id=" + post.Id, Ct)).Body)!;
        Assert.Null(headOff["keywords"]?.GetValue<string?>());
        Assert.DoesNotContain("name=\"keywords\"", headOff["html"]!.GetValue<string>(), StringComparison.Ordinal);

        var scoreBeforeKeywords = ApiClient.Json(await ApiClient.GetAsync(site, Api + $"/assessment/{post.Id}", users.Admin, cancellationToken: Ct)).GetProperty("seoScore").GetInt32();
        var latestPostForBulk = (await site.Content.GetAsync(post.Id, Ct))!;
        var bulkKwSave = await ApiClient.SendAsync(site, "POST", Api + "/bulk", new
        {
            items = new[] { new { latestPostForBulk.Id, latestPostForBulk.Version, Keywords = "ASMR，助眠、双耳录音, ASMR" } },
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal("saved", ApiClient.Json(bulkKwSave).GetProperty("items")[0].GetProperty("status").GetString());
        var scoreAfterKeywords = ApiClient.Json(await ApiClient.GetAsync(site, Api + $"/assessment/{post.Id}", users.Admin, cancellationToken: Ct)).GetProperty("seoScore").GetInt32();
        Assert.Equal(scoreBeforeKeywords, scoreAfterKeywords);

        var kwOnSettings = JsonNode.Parse((await ApiClient.GetAsync(site, Api + "/settings", users.Admin, cancellationToken: Ct)).Body)!;
        kwOnSettings["features"]!["metaKeywords"] = true;
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Api + "/settings", kwOnSettings, users.Admin, cancellationToken: Ct)).StatusCode);

        using (var homeOn = new HtmlParser().ParseDocument((await site.SendAsync("/", Ct)).Body))
        {
            Assert.Equal("首页, ASMR, 精选", Assert.Single(homeOn.QuerySelectorAll("head meta[name=keywords]")).GetAttribute("content"));
        }

        var sitePreview = await ApiClient.GetAsync(site, "/_np/site-preview", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, sitePreview.StatusCode);
        Assert.Equal("noindex", sitePreview.Headers["X-Robots-Tag"].ToString());
        using (var previewDoc = new HtmlParser().ParseDocument(sitePreview.Body))
        {
            Assert.Equal("noindex,nofollow", previewDoc.QuerySelector("head meta[name=robots]")!.GetAttribute("content"));
            Assert.Empty(previewDoc.QuerySelectorAll("head meta[name=keywords]"));
        }

        using (var googlebotDoc = new HtmlParser().ParseDocument((await site.SendAsync("/?np_test_robots=googlebot", Ct)).Body))
        {
            Assert.Equal("首页, ASMR, 精选", Assert.Single(googlebotDoc.QuerySelectorAll("head meta[name=keywords]")).GetAttribute("content"));
        }

        using (var joinedGooglebotDoc = new HtmlParser().ParseDocument((await site.SendAsync("/?np_test_robots=joined_googlebot", Ct)).Body))
        {
            Assert.Equal("首页, ASMR, 精选", Assert.Single(joinedGooglebotDoc.QuerySelectorAll("head meta[name=keywords]")).GetAttribute("content"));
        }

        using (var noneDoc = new HtmlParser().ParseDocument((await site.SendAsync("/?np_test_robots=max_snippet_none", Ct)).Body))
        {
            Assert.Equal("noindex,nofollow", noneDoc.QuerySelector("head meta[name=robots]")!.GetAttribute("content"));
            Assert.Empty(noneDoc.QuerySelectorAll("head meta[name=keywords]"));
        }
        using (var postOn = new HtmlParser().ParseDocument((await site.SendAsync("/public-guide", Ct)).Body))
        {
            Assert.Equal("ASMR, 助眠, 双耳录音", Assert.Single(postOn.QuerySelectorAll("head meta[name=keywords]")).GetAttribute("content"));
        }
        var headOn = JsonNode.Parse((await site.SendAsync(Api + "/head?id=" + post.Id, Ct)).Body)!;
        Assert.Equal("ASMR, 助眠, 双耳录音", headOn["keywords"]!.GetValue<string>());
        Assert.Contains("<meta name=\"keywords\" content=\"ASMR, 助眠, 双耳录音\">", headOn["html"]!.GetValue<string>(), StringComparison.Ordinal);

        using (var templatePost = new HtmlParser().ParseDocument((await site.SendAsync("/unfinished-metadata", Ct)).Body))
        {
            Assert.Equal("Unfinished metadata, SEO guides, ASMR, 助眠", Assert.Single(templatePost.QuerySelectorAll("head meta[name=keywords]")).GetAttribute("content"));
        }
        using (var termDefault = new HtmlParser().ParseDocument((await site.SendAsync("/category/seo-guides", Ct)).Body))
        {
            Assert.Equal("SEO guides, 分类合集", Assert.Single(termDefault.QuerySelectorAll("head meta[name=keywords]")).GetAttribute("content"));
        }
        _ = await site.Terms.SaveAsync(category.ToDraft() with
        {
            Fields = new Dictionary<string, JsonElement>(category.Fields, StringComparer.Ordinal) { ["seo_keywords"] = Text("术语专有，术语专有、精选") },
        }, Ct);
        using (var termOverride = new HtmlParser().ParseDocument((await site.SendAsync("/category/seo-guides", Ct)).Body))
        {
            Assert.Equal("术语专有, 精选", Assert.Single(termOverride.QuerySelectorAll("head meta[name=keywords]")).GetAttribute("content"));
        }

        _ = (await site.Content.SaveAsync(new ContentDraft("post")
        {
            Title = "Author Seed",
            Slug = "author-seed",
            Status = ContentStatus.Published,
            AuthorId = authorUser.Id,
        }, Ct)).Content!;
        using (var authorDefault = new HtmlParser().ParseDocument((await site.SendAsync("/author/" + authorUser.Slug, Ct)).Body))
        {
            Assert.Equal($"{authorUser.DisplayName}, 作者归档", Assert.Single(authorDefault.QuerySelectorAll("head meta[name=keywords]")).GetAttribute("content"));
        }
        var authorEntry = JsonNode.Parse((await ApiClient.GetAsync(site, Api + $"/authors/{authorUser.Id}", users.Admin, cancellationToken: Ct)).Body)!["settings"]!;
        authorEntry["keywords"] = "作者专词，助眠, 作者专词";
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Api + $"/authors/{authorUser.Id}", authorEntry, users.Admin, cancellationToken: Ct)).StatusCode);
        using (var authorOverride = new HtmlParser().ParseDocument((await site.SendAsync("/author/" + authorUser.Slug, Ct)).Body))
        {
            Assert.Equal("作者专词, 助眠", Assert.Single(authorOverride.QuerySelectorAll("head meta[name=keywords]")).GetAttribute("content"));
        }

        Assert.DoesNotContain("name=\"keywords\"", (await site.SendAsync("/protected-seo", Ct)).Body, StringComparison.Ordinal);
        Assert.DoesNotContain("私有敏感词", (await site.SendAsync("/protected-seo", Ct)).Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"keywords\"", (await site.SendAsync("/search?q=guide", Ct)).Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"keywords\"", (await site.SendAsync("/nope", Ct)).Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"keywords\"", (await site.SendAsync(ContentPreview.Path(post.Id), users.Admin, Ct)).Body, StringComparison.Ordinal);

        var bulkRow = Assert.Single(ApiClient.Json(await ApiClient.GetAsync(site, Api + $"/bulk?type=post&ids={post.Id}", users.Admin, cancellationToken: Ct)).GetProperty("items").EnumerateArray());
        Assert.Equal("ASMR，助眠、双耳录音, ASMR", bulkRow.GetProperty("keywords").GetString());

        var exportedSettings = await ApiClient.GetAsync(site, Api + "/export", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, exportedSettings.StatusCode);
        var exportNode = JsonNode.Parse(exportedSettings.Body)!;
        Assert.True(exportNode["settings"]!["features"]!["metaKeywords"]!.GetValue<bool>());
        Assert.Equal("首页，ASMR、精选, asmr", exportNode["settings"]!["home"]!["keywords"]!.GetValue<string>());
        var exportPreview = await ApiClient.SendAsync(site, "POST", Api + "/import/preview", new { format = "settings", content = exportedSettings.Body }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, exportPreview.StatusCode);

        const string wxr = """
            <rss version="2.0" xmlns:wp="http://wordpress.org/export/1.2/"><channel>
            <wp:wxr_version>1.2</wp:wxr_version><item><title>Guide</title><wp:post_type>post</wp:post_type><wp:post_name>public-guide</wp:post_name>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_metakeywords</wp:meta_key><wp:meta_value>迁移词一，迁移词二, 迁移词一</wp:meta_value></wp:postmeta>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_meta-robots-noindex</wp:meta_key><wp:meta_value>1</wp:meta_value></wp:postmeta></item></channel></rss>
            """;
        var preview = await ApiClient.SendAsync(site, "POST", Api + "/import/preview", new { format = "wxr", content = wxr }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        var token = ApiClient.Json(preview).GetProperty("token").GetString();
        Assert.Equal(1, ApiClient.Json(preview).GetProperty("matchCount").GetInt32());
        Assert.Contains("public-guide", (await site.SendAsync("/post-sitemap.xml", Ct)).Body, StringComparison.Ordinal);
        var applied = await ApiClient.SendAsync(site, "POST", Api + "/import", new { format = "wxr", content = wxr, token }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, applied.StatusCode);
        var importedPost = (await site.Content.GetAsync(post.Id, Ct))!;
        Assert.Equal("迁移词一，迁移词二, 迁移词一", importedPost.Fields.GetText("seo_keywords"));
        Assert.Equal("custom", importedPost.Fields.GetText("seo_focus_keyphrase"));

        using (var html = new HtmlParser().ParseDocument((await site.SendAsync("/public-guide", Ct)).Body))
        {
            Assert.Null(html.QuerySelector("head link[rel=canonical]"));
            Assert.Equal("noindex, follow", html.QuerySelector("head meta[name=robots]")!.GetAttribute("content"));
            Assert.Empty(html.QuerySelectorAll("head meta[name=keywords]"));
        }
        Assert.Null(JsonNode.Parse((await site.SendAsync(Api + "/head?id=" + post.Id, Ct)).Body)!["keywords"]?.GetValue<string?>());
        Assert.DoesNotContain("public-guide", (await site.SendAsync("/post-sitemap.xml", Ct)).Body, StringComparison.Ordinal);

        var selectedTerm = (await site.Terms.SaveAsync(new TermDraft("category") { Name = "Field notes", Slug = "field-notes" }, Ct)).Term!;
        var unassignedTerm = (await site.Terms.SaveAsync(new TermDraft("category") { Name = "Elsewhere", Slug = "elsewhere" }, Ct)).Term!;
        var assigned = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal) { ["category"] = [category.Id, selectedTerm.Id] };
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var beforeMapping = (await store.GetAsync(post.Id, Ct))!;
            _ = await store.SaveAsync(beforeMapping.ToDraft() with { Terms = assigned }, Ct);
        }

        // 源数字故意命中另一个本站术语。映射必须用分类法、源文章关联和别名。
        var sourceId = category.Id;
        var validDefinition = Definition("field-notes");
        var full = PrimaryExport(validDefinition, "field-notes", sourceId);
        var fullPreview = await PreviewAsync(full);
        Assert.Equal(1, fullPreview.GetProperty("matchCount").GetInt32());
        Assert.False((await ReadMappedContentAsync()).Fields.ContainsKey("seo_primary_category"));
        _ = await site.Terms.SaveAsync(selectedTerm.ToDraft() with { Name = "Field notes revised" }, Ct);
        Assert.Equal(StatusCodes.Status409Conflict, (await ApplyAsync(full, fullPreview)).StatusCode);
        var mapped = await ApplyAsync(full, await PreviewAsync(full));
        Assert.Equal(1, ApiClient.Json(mapped).GetProperty("appliedCount").GetInt32());
        var afterMapping = await ReadMappedContentAsync();
        Assert.Equal(selectedTerm.Id, afterMapping.Fields["seo_primary_category"].GetInt64());
        Assert.Equal(assigned["category"], afterMapping.Terms["category"]);

        foreach (var (export, reason) in new[]
        {
            (PrimaryExport("", "field-notes", sourceId), "has no unambiguous definition"),
            (PrimaryExport(validDefinition + Definition("elsewhere"), "field-notes", sourceId), "has no unambiguous definition"),
            (PrimaryExport(validDefinition, "seo-guides", sourceId), "is not assigned to the source item"),
            (PrimaryExport(Definition(unassignedTerm.Slug), unassignedTerm.Slug, sourceId), "is not assigned to the local content"),
        })
        {
            var unresolved = await PreviewAsync(export);
            Assert.Equal(0, unresolved.GetProperty("matchCount").GetInt32());
            Assert.Contains(unresolved.GetProperty("examples").EnumerateArray(), entry => entry.GetProperty("message").GetString()!.Contains(reason, StringComparison.Ordinal));
            Assert.Equal(0, ApiClient.Json(await ApplyAsync(export, unresolved)).GetProperty("appliedCount").GetInt32());
        }
        Assert.Equal(selectedTerm.Id, (await ReadMappedContentAsync()).Fields["seo_primary_category"].GetInt64());
        var clear = PrimaryExport("", "", 0);
        Assert.Equal(1, ApiClient.Json(await ApplyAsync(clear, await PreviewAsync(clear))).GetProperty("appliedCount").GetInt32());
        Assert.False((await ReadMappedContentAsync()).Fields.ContainsKey("seo_primary_category"));

        // —— 步骤：带连字符层级分类法（含早/晚于 SEO 注册）、48/49/50 字符边界、晚注册类型与分类法、面板/归一化/面包屑/WXR ——
        await using (var modelScope = site.CreateScope())
        {
            var contentTypes = modelScope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();
            var taxonomyRegistry = modelScope.ServiceProvider.GetRequiredService<ITaxonomyRegistry>();
            var listRegistry = modelScope.ServiceProvider.GetRequiredService<IAdminListRegistry>();
            var postDef = contentTypes.Get("post");

            var field48 = "seo_primary_" + BoundaryTax48.Replace('-', '_');
            var field49 = "seo_pt_" + BoundaryTax49.Replace('-', '_');
            var field50 = "seo_pt_" + BoundaryTax50.Replace('-', '_');
            Assert.Equal(60, field48.Length);
            Assert.Equal(56, field49.Length);
            Assert.Equal(57, field50.Length);

            foreach (var (taxName, expectedField) in new[]
            {
                ("category", "seo_primary_category"),
                ("work-region", "seo_primary_work_region"),
                ("creator-group", "seo_primary_creator_group"),
                (BoundaryTax48, field48),
                (BoundaryTax49, field49),
                (BoundaryTax50, field50),
            })
            {
                var field = postDef.Field(expectedField);
                Assert.NotNull(field);
                Assert.Equal(FieldTypes.Integer, field!.Type);
                Assert.Equal(taxName, field.Label);
                Assert.Equal("Primary term ID", field.Description);
            }

            var lateType = contentTypes.Get("work-item");
            Assert.NotNull(lateType.Field("seo_title"));
            Assert.NotNull(lateType.Field("seo_primary_work_format"));
            Assert.Contains(listRegistry.Find("work-item")!.Columns, static column => column.Id == "seo-score");
            Assert.NotNull(taxonomyRegistry.Get("work-series").Field("seo_title"));

            var hooks = modelScope.ServiceProvider.GetRequiredService<IHooks>();
            var panels = await hooks.ApplyAsync(ContentEditorHooks.Panels, [], postDef, Ct);
            var seoPanel = Assert.Single(panels, static panel => panel.PluginId == "netpress.seo-tools");
            Assert.Contains("seo_primary_work_region", seoPanel.Fields);
            Assert.Contains("seo_primary_creator_group", seoPanel.Fields);
            Assert.Contains(field50, seoPanel.Fields);
            var panelPrimary = seoPanel.Data!.Value.GetProperty("primaryFields");
            Assert.Equal("seo_primary_work_region", panelPrimary.GetProperty("work-region").GetString());
            Assert.Equal("seo_primary_creator_group", panelPrimary.GetProperty("creator-group").GetString());
            Assert.Equal(field50, panelPrimary.GetProperty(BoundaryTax50).GetString());
        }

        var regionAlpha = (await site.Terms.SaveAsync(new TermDraft("work-region") { Name = "Region Alpha", Slug = "region-alpha" }, Ct)).Term!;
        const string regionAdmin = "/admin/terms/work-region";
        using (var create = new HtmlParser().ParseDocument((await site.SendAsync(regionAdmin, users.Admin, Ct)).Body))
        {
            var field = Assert.Single(create.QuerySelectorAll(".pg-terms__form [name^='field.']"));
            Assert.Equal("field.homepage_template", field.GetAttribute("name"));
        }
        using (var termEdit = new HtmlParser().ParseDocument((await site.SendAsync($"{regionAdmin}?edit={regionAlpha.Id}", users.Admin, Ct)).Body))
        {
            Assert.NotNull(termEdit.QuerySelector(".pg-term-edit [name='field.homepage_template']"));
            Assert.NotNull(termEdit.QuerySelector("[data-np-term-panel] [name='field.seo_title']"));
        }

        var regionBeta = (await site.Terms.SaveAsync(new TermDraft("work-region") { Name = "Region Beta", Slug = "region-beta" }, Ct)).Term!;
        var longTerm = (await site.Terms.SaveAsync(new TermDraft(BoundaryTax50) { Name = "Long Tax Term", Slug = "long-tax-term" }, Ct)).Term!;
        var longField50 = "seo_pt_" + BoundaryTax50.Replace('-', '_');
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var currentPost = (await store.GetAsync(post.Id, Ct))!;
            var fieldsWithHyphen = new Dictionary<string, JsonElement>(currentPost.Fields, StringComparer.Ordinal)
            {
                ["seo_primary_work_region"] = JsonSerializer.SerializeToElement(regionBeta.Id),
                [longField50] = JsonSerializer.SerializeToElement(longTerm.Id),
            };
            var savedPrimary = await store.SaveAsync(currentPost.ToDraft() with
            {
                Fields = fieldsWithHyphen,
                Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal)
                {
                    ["category"] = [category.Id, selectedTerm.Id],
                    ["work-region"] = [regionAlpha.Id, regionBeta.Id],
                    [BoundaryTax50] = [longTerm.Id],
                },
            }, Ct);
            Assert.False(savedPrimary.Vetoed);
            Assert.Equal(regionBeta.Id, savedPrimary.Content!.Fields["seo_primary_work_region"].GetInt64());
            Assert.Equal(longTerm.Id, savedPrimary.Content!.Fields[longField50].GetInt64());

            var crumbsSettings = JsonNode.Parse((await ApiClient.GetAsync(site, Api + "/settings", users.Admin, cancellationToken: Ct)).Body)!;
            crumbsSettings["breadcrumbTaxonomy"] = "work-region";
            Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Api + "/settings", crumbsSettings, users.Admin, cancellationToken: Ct)).StatusCode);

            using (var crumbsHtml = new HtmlParser().ParseDocument((await site.SendAsync("/public-guide", Ct)).Body))
            {
                var graph = Assert.Single(crumbsHtml.QuerySelectorAll("script[type='application/ld+json']")).TextContent;
                Assert.Contains("BreadcrumbList", graph, StringComparison.Ordinal);
                Assert.Contains("Region Beta", graph, StringComparison.Ordinal);
            }

            // 解除长分类法术语关联后，NormalizeAsync 必须识别 seo_pt_* 前缀并自动清理。
            var clearedLong = await store.SaveAsync(savedPrimary.Content.ToDraft() with
            {
                Terms = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal)
                {
                    ["category"] = [category.Id, selectedTerm.Id],
                    ["work-region"] = [regionAlpha.Id, regionBeta.Id],
                },
            }, Ct);
            Assert.False(clearedLong.Content!.Fields.ContainsKey(longField50));
            Assert.Equal(regionBeta.Id, clearedLong.Content.Fields["seo_primary_work_region"].GetInt64());

            // 整站 WXR 钩子（WxrHooks.ContentFields）应将 _yoast_wpseo_primary_work-region 映射到 seo_primary_work_region。
            var hooks = scope.ServiceProvider.GetRequiredService<IHooks>();
            var postDef = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>().Get("post");
            var problems = new List<string>();
            var wxrContext = new WxrContentFieldsContext(
                postDef,
                [new KeyValuePair<string, string>("_yoast_wpseo_primary_work-region", "9999")],
                (tax, id) => tax == "work-region" && id == 9999 ? regionAlpha.Id : null,
                problems.Add);
            var importedFields = await hooks.ApplyAsync(WxrHooks.ContentFields, new Dictionary<string, JsonElement>(), wxrContext, Ct);
            Assert.Empty(problems);
            Assert.Equal(regionAlpha.Id, importedFields["seo_primary_work_region"].GetInt64());
        }

        var hyphenWxr = FormattableString.Invariant($"""
            <rss version="2.0" xmlns:wp="http://wordpress.org/export/1.2/"><channel>
            <wp:wxr_version>1.2</wp:wxr_version>
            <wp:term><wp:term_id>{sourceId + 500}</wp:term_id><wp:term_taxonomy>work-region</wp:term_taxonomy><wp:term_slug>region-alpha</wp:term_slug></wp:term>
            <item><title>Guide</title><wp:post_type>post</wp:post_type><wp:post_name>public-guide</wp:post_name>
            <category domain="work-region" nicename="region-alpha">region-alpha</category>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_primary_work-region</wp:meta_key><wp:meta_value>{sourceId + 500}</wp:meta_value></wp:postmeta></item></channel></rss>
            """);
        var hyphenPreview = await PreviewAsync(hyphenWxr);
        Assert.Equal(1, hyphenPreview.GetProperty("matchCount").GetInt32());
        Assert.Equal(1, ApiClient.Json(await ApplyAsync(hyphenWxr, hyphenPreview)).GetProperty("appliedCount").GetInt32());
        Assert.Equal(regionAlpha.Id, (await ReadMappedContentAsync()).Fields["seo_primary_work_region"].GetInt64());

        var noMapSettings = JsonNode.Parse((await ApiClient.GetAsync(site, Api + "/settings", users.Admin, cancellationToken: Ct)).Body)!;
        noMapSettings["features"]!["sitemap"] = false;
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Api + "/settings", noMapSettings, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/post-sitemap.xml", Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/sitemap-tax-category/1.xml", Ct)).StatusCode);

        Assert.True((await site.ReloadAsync(builtins, Ct)).Succeeded);
        var before = (await site.Content.GetAsync(post.Id, Ct))!;
        var ordinary = await site.Content.SaveAsync(before.ToDraft() with { Title = "Title while inactive", Fields = new Dictionary<string, JsonElement>() }, Ct);
        Assert.False(ordinary.Vetoed);
        Assert.True((await site.ReloadAsync(enabled, Ct)).Succeeded);
        var after = (await site.Content.GetAsync(post.Id, Ct))!;
        Assert.Equal("A bulk title", after.Fields.GetText("seo_title"));
        Assert.Equal("noindex", after.Fields.GetText("seo_index"));
        Assert.Equal("Title while inactive", after.Title);
        var index = await site.SendAsync(ContentPreview.Path(post.Id), users.Admin, Ct);
        Assert.DoesNotContain("A bulk title", index.Body, StringComparison.Ordinal);

        string Definition(string slug) => FormattableString.Invariant($"<wp:category><wp:term_id>{sourceId}</wp:term_id><wp:category_nicename>{slug}</wp:category_nicename></wp:category>");

        static string PrimaryExport(string definitions, string slug, long id) => FormattableString.Invariant($"""
            <rss version="2.0" xmlns:wp="http://wordpress.org/export/1.2/"><channel>
            <wp:wxr_version>1.2</wp:wxr_version>{definitions}
            <item><title>Guide</title><wp:post_type>post</wp:post_type><wp:post_name>public-guide</wp:post_name>
            <category domain="category" nicename="{slug}">{slug}</category>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_primary_category</wp:meta_key><wp:meta_value>{id}</wp:meta_value></wp:postmeta></item></channel></rss>
            """);

        async Task<JsonElement> PreviewAsync(string export)
        {
            var result = await ApiClient.SendAsync(site, "POST", Api + "/import/preview", new { format = "wxr", content = export }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
            return ApiClient.Json(result);
        }

        Task<TestResponse> ApplyAsync(string export, JsonElement previous) =>
            ApiClient.SendAsync(site, "POST", Api + "/import", new { format = "wxr", content = export, token = previous.GetProperty("token").GetString() }, users.Admin, cancellationToken: Ct);

        async Task<Content> ReadMappedContentAsync()
        {
            await using var scope = site.CreateScope();
            return (await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(post.Id, Ct))!;
        }
    }

    [Theory]
    [InlineData("sqlite")]
    [InlineData("mysql")]
    [InlineData("postgres")]
    public async Task 保存草稿预览全量筛选与旧内容回填共用评分(string provider)
    {
        await using var database = await ContentQueryDatabase.CreateForEngineAsync(
            provider, Ct, provider == "postgres" ? null : new AssessmentInterceptor());
        await using var factory = new SiteFactory(database.Provider, database.ConnectionString);
        TypePluginSource.Entry[] builtins = [typeof(PostsPlugin)];
        TypePluginSource.Entry[] enabled = [.. builtins, new(typeof(SeoToolsPlugin), Origin: PluginOrigin.Development)];
        await using var site = await factory.CreateAsync(enabled, cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        Assert.True((await site.ReloadAsync(builtins, Ct)).Succeeded);
        var legacy = (await site.Content.SaveAsync(new ContentDraft("post")
        {
            Title = "Existing post",
            Status = ContentStatus.Published,
            Body = BlockTree.Parse("""{"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"A simple note. It predates the score."}}]}"""),
        }, Ct)).Content!;
        Assert.True((await site.ReloadAsync(enabled, Ct)).Succeeded);

        const string bodyJson = """
            {"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"A bicycle is easy to ride. Check both tires."}},
            {"type":"core/image","attrs":{"url":"/one.png","alt":"Photo of a bicycle"}},
            {"type":"core/image","attrs":{"url":"/two.png","alt":"Photo of a bicycle"}},
            {"type":"core/image","attrs":{"url":"/three.png","alt":"IMG_003.png"}},
            {"type":"core/image","attrs":{"url":"/four.png","alt":"bicycle bicycle bicycle"}},
            {"type":"core/image","attrs":{"url":"/decorative.png","alt":"image","isDecorative":true}}]}
            """;
        var post = (await site.Content.SaveAsync(new ContentDraft("post")
        {
            Title = "Bicycle guide",
            Slug = "bicycle-guide",
            Locale = "en-US",
            Status = ContentStatus.Published,
            Body = BlockTree.Parse(bodyJson),
            Fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["seo_focus_keyphrase"] = Text("bicycle") },
        }, Ct)).Content!;
        var assessmentUrl = Api + $"/assessment/{post.Id}";
        await using (var scope = site.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var score = await db.Documents.AsNoTracking().SingleAsync(row => row.PluginId == "netpress.seo-tools" && row.Collection == "content-assessment", Ct);
            Assert.NotNull(score.Index1);
            Assert.Contains("v2.alt-duplicate:", score.Index3, StringComparison.Ordinal);
        }
        Assert.Equal(401, (await site.SendAsync(assessmentUrl, Ct)).StatusCode);
        Assert.Equal(403, (await ApiClient.GetAsync(site, assessmentUrl, users.Author, cancellationToken: Ct)).StatusCode);
        var savedResponse = await ApiClient.GetAsync(site, assessmentUrl, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, savedResponse.StatusCode);
        var saved = ApiClient.Json(savedResponse);
        Assert.Equal(post.Version, saved.GetProperty("contentVersion").GetInt32());
        Assert.True(saved.GetProperty("seoScore").GetInt32() > 0);
        Assert.Equal("good", saved.GetProperty("readabilityLevel").GetString());
        var imageChecks = saved.GetProperty("images").EnumerateArray().ToDictionary(c => c.GetProperty("code").GetString()!, StringComparer.Ordinal);
        Assert.Equal(2, imageChecks["alt-duplicate"].GetProperty("count").GetInt32());
        Assert.True(imageChecks["alt-redundant"].GetProperty("score").GetInt32() < 9);
        Assert.True(imageChecks["alt-description"].GetProperty("score").GetInt32() < 9);
        Assert.True(imageChecks["alt-stuffing"].GetProperty("score").GetInt32() < 9);

        var preview = await ApiClient.SendAsync(site, "POST", Api + "/assessment", new
        {
            post.Id,
            post.Type,
            post.Title,
            post.Slug,
            body = JsonNode.Parse(bodyJson),
            keyphrase = "",
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, preview.StatusCode);
        Assert.Equal(-1, ApiClient.Json(preview).GetProperty("contentVersion").GetInt32());
        Assert.Equal("unscored", ApiClient.Json(preview).GetProperty("seoLevel").GetString());
        var level = saved.GetProperty("seoLevel").GetString();
        var filterUrl = Api + $"/bulk?type=post&quality={level}&readability=good&image=alt-duplicate&ids={post.Id},{legacy.Id}";
        var matches = await ApiClient.GetAsync(site, filterUrl, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, matches.StatusCode);
        var row = Assert.Single(ApiClient.Json(matches).GetProperty("items").EnumerateArray());
        Assert.Equal(post.Id, row.GetProperty("id").GetInt64());
        Assert.Equal(saved.GetRawText(), row.GetProperty("assessment").GetRawText());

        await using (var scope = site.CreateScope())
        {
            const string jobType = "seo-tools.assessment-backfill";
            var services = scope.ServiceProvider;
            var definition = services.GetRequiredService<IJobRegistry>().Find(jobType)!;
            var job = await services.GetRequiredService<IJobQueue>().EnqueueAsync(jobType, cancellationToken: Ct);
            var handler = (IJob)ActivatorUtilities.GetServiceOrCreateInstance(services, definition.HandlerType);
            await handler.RunAsync(new JobContext { Job = job, Services = services, CancellationToken = Ct });
        }
        var preserved = (await site.Content.GetAsync(legacy.Id, Ct))!;
        Assert.Equal(legacy.Version, preserved.Version);
        Assert.Equal(legacy.UpdatedAt, preserved.UpdatedAt);
        Assert.Equal(legacy.Body, preserved.Body);
        var backfilled = await ApiClient.GetAsync(site, Api + "/bulk?type=post&quality=unscored&readability=good", users.Admin, cancellationToken: Ct);
        Assert.Equal(legacy.Id, Assert.Single(ApiClient.Json(backfilled).GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64());

        var edited = await ApiClient.SendAsync(site, "POST", Api + "/bulk", new { items = new[] { new { post.Id, post.Version, keyphrase = "" } } }, users.Admin, cancellationToken: Ct);
        Assert.Equal("saved", ApiClient.Json(edited).GetProperty("items")[0].GetProperty("status").GetString());
        Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, filterUrl, users.Admin, cancellationToken: Ct)).GetProperty("items").EnumerateArray());
        await using var finalScope = site.CreateScope();
        Assert.True(await finalScope.ServiceProvider.GetRequiredService<IContentStore>().DeleteAsync(post.Id, Ct));
        var remaining = await finalScope.ServiceProvider.GetRequiredService<NetPressDbContext>().Documents
            .CountAsync(row => row.PluginId == "netpress.seo-tools" && row.Collection == "content-assessment", Ct);
        Assert.Equal(1, remaining);

        // 外部特色图在 SeoTools 元数据、Image Sitemap 与草稿评分等价缓存判定中的完整联动
        var extSeoPost = (await site.Content.SaveAsync(new ContentDraft("post")
        {
            Title = "External Featured SEO",
            Slug = "external-featured-seo",
            Status = ContentStatus.Published,
            FeaturedImageUrl = "https://cdn.seo.test/ext-hero.webp",
            FeaturedImageAlt = "External hero image",
        }, Ct)).Content!;
        using (var extSeoHtml = new HtmlParser().ParseDocument((await site.SendAsync("/external-featured-seo", Ct)).Body))
        {
            Assert.Equal("https://cdn.seo.test/ext-hero.webp", Assert.Single(extSeoHtml.QuerySelectorAll("head meta[property='og:image']")).GetAttribute("content"));
        }
        var extSitemap = await site.SendAsync("/post-sitemap.xml", Ct);
        Assert.Equal(StatusCodes.Status200OK, extSitemap.StatusCode);
        Assert.Contains("https://cdn.seo.test/ext-hero.webp", extSitemap.Body, StringComparison.Ordinal);
        var extAssessment = await ApiClient.SendAsync(site, "POST", Api + "/assessment", new
        {
            extSeoPost.Id,
            extSeoPost.Type,
            extSeoPost.Title,
            extSeoPost.Slug,
            body = JsonNode.Parse(extSeoPost.Body.ToJson()),
            featuredImageUrl = "https://cdn.seo.test/ext-hero-draft.webp",
            featuredImageAlt = "Draft alt",
            keyphrase = "",
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, extAssessment.StatusCode);
        Assert.Equal(-1, ApiClient.Json(extAssessment).GetProperty("contentVersion").GetInt32());
    }

    private sealed class RobotsHeaderPipelineStub : IShellPipelineContributor
    {
        public int Order => int.MaxValue - 2;

        public void Configure(IApplicationBuilder app, ShellBuildContext context)
        {
            app.Use(async (http, next) =>
            {
                if (http.Request.Query.TryGetValue("np_test_robots", out var mode))
                {
                    http.Response.Headers.CacheControl = "no-store";
                    http.Response.Headers["X-Robots-Tag"] = mode.ToString() switch
                    {
                        "googlebot" => "googlebot: noindex",
                        "joined_googlebot" => "max-snippet: -1, googlebot: nofollow, noindex",
                        _ => "max-snippet: -1, none",
                    };
                }

                await next(http);
            });
        }
    }

    private sealed class AssessmentInterceptor : IInterceptor;

    private sealed class EarlyTaxonomyFixturePlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            shell.Taxonomies.Add("work-region", static t => t.Label("Work region").Hierarchical().Public("work-region").For("post")
                .Fields(static fields => fields.Text("homepage_template", "Homepage template")));
            shell.Taxonomies.Add(BoundaryTax48, static t => t.Label("Boundary 48").Hierarchical().For("post"));
            shell.Taxonomies.Add(BoundaryTax49, static t => t.Label("Boundary 49").Hierarchical().For("post"));
            shell.Taxonomies.Add(BoundaryTax50, static t => t.Label("Boundary 50").Hierarchical().For("post"));
        }
    }

    private sealed class LateTaxonomyFixturePlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            shell.Taxonomies.Add("creator-group", static t => t.Label("Creator group").Hierarchical().Public("creator-group").For("post"));
            shell.Taxonomies.Add("work-format", static t => t.Label("Work format").Hierarchical().Public("work-format"));
            shell.Taxonomies.Add("work-series", static t => t.Label("Work series").Public("work-series").For("post"));
            shell.ContentTypes.Add("work-item", static t => t.Label("Work item").Public("/works/{slug}", "works").Taxonomies("work-format"));
        }
    }

    private static JsonElement Text(string value) => JsonSerializer.SerializeToElement(value);
}
