using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Plugins.SeoTools;
using NetPress.Settings;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

public sealed class SeoSchemaIndexTests
{
    private const string Api = "/api/netpress.seo-tools/v1";
    private const string Shard = "/api/v1/seo/schema-aggregator/product";
    private const string Index = "/schemamap.xml";
    private const string BaseUrl = "https://seo-schema.example.test";
    private const string RobotsAllow = "Allow: /api/v1/seo/schema-aggregator/";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Schema索引仅聚合匿名可索引内容并与前台共用节点()
    {
        TypePluginSource.Entry[] plugins = [typeof(PostsPlugin), typeof(SchemaCatalogPlugin), new(typeof(SeoToolsPlugin), Origin: PluginOrigin.Development)];
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(plugins, cancellationToken: Ct);
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("Schema catalog", BaseUrl, "en-US", "UTC", cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        Assert.Equal(404, (await site.SendAsync(Index, Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync(Shard, Ct)).StatusCode);
        Assert.DoesNotContain(RobotsAllow, (await site.SendAsync("/robots.txt", Ct)).Body, StringComparison.Ordinal);

        var bootstrap = await ApiClient.GetAsync(site, Api + "/bootstrap", users.Admin, cancellationToken: Ct);
        Assert.Equal(200, bootstrap.StatusCode);
        var settings = JsonNode.Parse(bootstrap.Body)!["settings"]!;
        settings["features"]!["schemaAggregation"] = true;
        settings["features"]!["sitemap"] = false;
        settings["contentTypes"]!["product"] = new JsonObject { ["title"] = "" };
        var saved = await ApiClient.SendAsync(site, "PUT", Api + "/settings", settings, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, saved.StatusCode);
        var robots = (await site.SendAsync("/robots.txt", Ct)).Body;
        Assert.Contains("Disallow: /api/", robots, StringComparison.Ordinal);
        Assert.Contains(RobotsAllow, robots, StringComparison.Ordinal);

        var firstPublished = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        static ContentDraft Product(string slug, DateTimeOffset published) => new("product") { Title = slug, Slug = slug, Status = ContentStatus.Published, PublishedAt = published };
        var hidden = new[]
        {
            Product("draft-sentinel", firstPublished) with { Status = ContentStatus.Draft },
            Product("private-sentinel", firstPublished) with { Status = ContentStatus.Private },
            Product("protected-sentinel", firstPublished) with { Password = "test-password" },
            Product("noindex-sentinel", firstPublished) with { Fields = Field("seo_index", "noindex") },
            Product("canonical-sentinel", firstPublished) with { Fields = Field("seo_canonical", "https://other.example.test/") },
        };
        var catalog = await site.Services.GetRequiredService<IContentGroupCreator>().CreateGroupAsync(hidden.Length + 101, _ =>
            [.. hidden, .. Enumerable.Range(1, 101).Select(number => Product($"product-{number.ToString("D3", CultureInfo.InvariantCulture)}", firstPublished.AddMinutes(number)))], Ct);

        var response = await site.SendAsync(Index, Ct);
        Assert.Equal(200, response.StatusCode);
        Assert.Equal("application/xml; charset=utf-8", response.Headers.ContentType);
        Assert.Equal("noindex, follow", response.Headers["X-Robots-Tag"]);
        Assert.Equal("no-store", response.Headers.CacheControl);
        XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
        XNamespace sf = "http://schema.org/schemas/schemafeed/0.1";
        var xml = XDocument.Parse(response.Body);
        Assert.Equal(ns + "urlset", xml.Root!.Name);
        var links = xml.Root.Elements(ns + "url").ToArray();
        Assert.Equal([BaseUrl + Shard, BaseUrl + Shard + "/2"], links.Select(link => link.Element(ns + "loc")!.Value));
        Assert.All(links, link =>
        {
            Assert.Equal("structuredData/schema.org", (string?)link.Attribute("contentType"));
            Assert.Equal("structuredData/schema.org", (string?)link.Element(sf + "contentType"));
            Assert.Equal("daily", (string?)link.Element(ns + "changefreq"));
            Assert.Equal("0.8", (string?)link.Element(ns + "priority"));
            Assert.True(DateTimeOffset.TryParseExact((string?)link.Element(ns + "lastmod"), "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _));
        });
        var head = await site.SendAsync(new TestRequest(Index) { Method = "HEAD" }, Ct);
        Assert.Equal(200, head.StatusCode);
        Assert.Equal(response.Headers.ContentLength, head.Headers.ContentLength);
        Assert.Empty(head.Body);

        var first = await site.SendAsync(Shard, users.Admin, Ct);
        var second = await site.SendAsync(Shard + "/2", Ct);
        Assert.Equal(200, first.StatusCode);
        Assert.Equal(200, second.StatusCode);
        Assert.Equal("application/json; charset=utf-8", first.Headers.ContentType);
        Assert.Equal(first.Body, (await site.SendAsync(Shard + "/1", Ct)).Body);
        Assert.Equal(404, (await site.SendAsync(Shard + "/3", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync(Shard + "/0", Ct)).StatusCode);
        Assert.DoesNotContain("sentinel", first.Body, StringComparison.Ordinal);
        var firstNodes = Nodes(first.Body);
        var secondNodes = Nodes(second.Body);
        Assert.Equal(100, firstNodes.Count(static item => (string?)item["@type"] == "WebPage"));
        Assert.Single(firstNodes, static item => (string?)item["@type"] == "WebSite");
        Assert.Single(firstNodes, static item => (string?)item["@type"] == "Organization");
        Assert.Single(secondNodes, static item => (string?)item["@type"] == "WebPage");
        Assert.All(firstNodes, node => Assert.Equal("https://schema.org", (string?)node["@context"]));
        Assert.Contains(secondNodes, item => (string?)item["url"] == BaseUrl + "/catalog/product-101");

        using (var page = new HtmlParser().ParseDocument((await site.SendAsync("/catalog/product-001", Ct)).Body))
        {
            var document = JsonNode.Parse(Assert.Single(page.QuerySelectorAll("script[type='application/ld+json']")).TextContent)!;
            foreach (var node in document["@graph"]!.AsArray().OfType<JsonObject>())
            {
                var aggregate = Assert.Single(firstNodes, part => (string?)part["@id"] == (string?)node["@id"]);
                aggregate.Remove("@context");
                Assert.True(JsonNode.DeepEquals(node, aggregate));
            }
        }

        var last = Assert.Single(catalog, item => item.Slug == "product-101");
        _ = await site.Content.SaveAsync(last.ToDraft() with { Fields = Field("seo_index", "noindex") }, Ct);
        Assert.Equal(404, (await site.SendAsync(Shard + "/2", Ct)).StatusCode);
        Assert.DoesNotContain("product/2", (await site.SendAsync(Index, Ct)).Body, StringComparison.Ordinal);

        settings = JsonNode.Parse(saved.Body)!;
        settings["contentTypes"]!["product"]!["index"] = false;
        saved = await ApiClient.SendAsync(site, "PUT", Api + "/settings", settings, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, saved.StatusCode);
        Assert.Equal(404, (await site.SendAsync(Shard, Ct)).StatusCode);
        Assert.Empty(XDocument.Parse((await site.SendAsync(Index, Ct)).Body).Root!.Elements());

        settings = JsonNode.Parse(saved.Body)!;
        settings["features"]!["schema"] = false;
        settings["contentTypes"]!["product"]!["index"] = true;
        saved = await ApiClient.SendAsync(site, "PUT", Api + "/settings", settings, users.Admin, cancellationToken: Ct);
        Assert.Equal(200, saved.StatusCode);
        Assert.Equal(404, (await site.SendAsync(Index, Ct)).StatusCode);
        settings = JsonNode.Parse(saved.Body)!;
        settings["features"]!["schema"] = true;
        settings["home"]!["index"] = false;
        Assert.Equal(200, (await ApiClient.SendAsync(site, "PUT", Api + "/settings", settings, users.Admin, cancellationToken: Ct)).StatusCode);

        var options = site.Services.GetRequiredService<ISiteOptions>();
        var homepage = (await site.Content.SaveAsync(new ContentDraft("page") { Title = "Selected front", Slug = "selected-front", Status = ContentStatus.Published }, Ct)).Content!;
        var postsPage = (await site.Content.SaveAsync(new ContentDraft("page") { Title = "Selected posts", Slug = "selected-posts", Status = ContentStatus.Published }, Ct)).Content!;
        await options.SaveReadingAsync((await options.ReadingAsync(Ct)) with { FrontPage = FrontPageMode.Page, FrontPageId = homepage.Id, PostsPageId = postsPage.Id }, Ct);
        const string pageShard = "/api/v1/seo/schema-aggregator/page";
        var pages = Nodes((await site.SendAsync(pageShard, Ct)).Body);
        Assert.Contains(pages, item => (string?)item["@id"] == BaseUrl + "/#webpage");
        Assert.Contains(pages, item => (string?)item["@id"] == BaseUrl + "/selected-posts#webpage");
        Assert.DoesNotContain(pages, item => (string?)item["@id"] == BaseUrl + "/selected-front#webpage");

        _ = await site.Content.SaveAsync(homepage.ToDraft() with { Fields = Field("seo_index", "noindex") }, Ct);
        using (var front = new HtmlParser().ParseDocument((await site.SendAsync("/", Ct)).Body))
        {
            Assert.Contains("noindex", front.QuerySelector("head meta[name=robots]")!.GetAttribute("content"), StringComparison.Ordinal);
        }
        Assert.DoesNotContain(Nodes((await site.SendAsync(pageShard, Ct)).Body), item => (string?)item["@id"] == BaseUrl + "/#webpage");
        await options.SaveReadingAsync((await options.ReadingAsync(Ct)) with { SearchEngineVisible = false }, Ct);
        Assert.Equal(404, (await site.SendAsync(Index, users.Admin, Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync(Shard, users.Admin, Ct)).StatusCode);
        Assert.DoesNotContain(RobotsAllow, (await site.SendAsync("/robots.txt", Ct)).Body, StringComparison.Ordinal);
    }

    private static Dictionary<string, JsonElement> Field(string name, string value) => new(StringComparer.Ordinal) { [name] = JsonSerializer.SerializeToElement(value) };

    private static JsonObject[] Nodes(string body) => [.. body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static line => JsonNode.Parse(line)!.AsObject())];

    public sealed class SchemaCatalogPlugin : Plugin
    {
        public override void Configure(IShellBuilder shell) => shell.ContentTypes.Add("product", static type => type.Label("Catalog")
            .Public("/catalog/{slug}", "catalog").Supports(ContentFeature.Title | ContentFeature.Body).Admin());
    }
}
