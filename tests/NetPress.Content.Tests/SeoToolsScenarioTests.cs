using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Feeds;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Modules.Sitemaps;
using NetPress.Plugins.SeoTools;
using NetPress.Routing;

namespace NetPress.Contents.Tests;

public sealed class SeoToolsScenarioTests
{
    private const string Api = "/api/netpress.seo-tools/v1";
    private const string Url = "https://seo-tools.example.test";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 站点SEO设置编改迁移公开输出与停用保留()
    {
        TypePluginSource.Entry[] builtins = [typeof(PostsPlugin), typeof(SeoPlugin), typeof(SitemapsPlugin), typeof(FeedsPlugin)];
        TypePluginSource.Entry[] enabled = [.. builtins, new(typeof(SeoToolsPlugin), Origin: PluginOrigin.Development)];
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(enabled, cancellationToken: Ct);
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

        const string wxr = """
            <rss version="2.0" xmlns:wp="http://wordpress.org/export/1.2/"><channel>
            <wp:wxr_version>1.2</wp:wxr_version><item><title>Guide</title><wp:post_type>post</wp:post_type><wp:post_name>public-guide</wp:post_name>
            <wp:postmeta><wp:meta_key>_yoast_wpseo_meta-robots-noindex</wp:meta_key><wp:meta_value>1</wp:meta_value></wp:postmeta></item></channel></rss>
            """;
        var preview = await ApiClient.SendAsync(site, "POST", Api + "/import/preview", new { format = "wxr", content = wxr }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        var token = ApiClient.Json(preview).GetProperty("token").GetString();
        Assert.Equal(1, ApiClient.Json(preview).GetProperty("matchCount").GetInt32());
        Assert.Contains("public-guide", (await site.SendAsync("/post-sitemap.xml", Ct)).Body, StringComparison.Ordinal);
        var applied = await ApiClient.SendAsync(site, "POST", Api + "/import", new { format = "wxr", content = wxr, token }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, applied.StatusCode);
        using (var html = new HtmlParser().ParseDocument((await site.SendAsync("/public-guide", Ct)).Body))
        {
            Assert.Null(html.QuerySelector("head link[rel=canonical]"));
            Assert.Equal("noindex, follow", html.QuerySelector("head meta[name=robots]")!.GetAttribute("content"));
        }
        Assert.DoesNotContain("public-guide", (await site.SendAsync("/post-sitemap.xml", Ct)).Body, StringComparison.Ordinal);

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
    }

    private static JsonElement Text(string value) => JsonSerializer.SerializeToElement(value);
}
