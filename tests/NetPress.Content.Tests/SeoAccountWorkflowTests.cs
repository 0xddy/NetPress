using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Plugins.SeoTools;
using NetPress.Users;

namespace NetPress.Contents.Tests;

public sealed class SeoAccountWorkflowTests
{
    private const string Api = "/api/netpress.seo-tools/v1";
    private const string SiteUrl = "https://seo-account.example.test";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 分析偏好按账号隔离且作者资料只改动授权的公开输出()
    {
        TypePluginSource.Entry[] plugins = [typeof(PostsPlugin), typeof(SeoPlugin), new(typeof(SeoToolsPlugin), Origin: PluginOrigin.Development)];
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(plugins, cancellationToken: Ct);
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("SEO Workshop", SiteUrl, "en-US", "UTC", cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var authorId = users.Author.GetUserId()!.Value;
        var authorApi = $"{Api}/authors/{authorId.ToString(CultureInfo.InvariantCulture)}";
        const string preferencesApi = Api + "/preferences";
        var prefs = new { Version = 0, DisableSeo = true, DisableReadability = true, DisableInclusiveLanguage = true };

        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, preferencesApi, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "PUT", preferencesApi, prefs, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Api + "/authors", users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, authorApi, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "PUT", authorApi, prefs, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.GetAsync(site, "/admin/seo/preferences", users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/admin/seo/authors", users.Author, cancellationToken: Ct)).StatusCode);

        var post = Assert.IsType<Content>((await site.Content.SaveAsync(new ContentDraft("post")
        {
            AuthorId = authorId,
            Title = "Field guide",
            Slug = "field-guide",
            Status = ContentStatus.Published,
            Body = new BlockTree
            {
                Blocks = [new Block { Type = "core/paragraph", Attrs = JsonSerializer.SerializeToElement(new { text = "This field guide helps identify local plants." }) }],
            },
            Fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["seo_focus_keyphrase"] = JsonSerializer.SerializeToElement("field guide") },
        }, Ct)).Content);
        var scorePath = $"{Api}/assessment/{post.Id.ToString(CultureInfo.InvariantCulture)}";
        var initial = ApiClient.Json(await ApiClient.GetAsync(site, scorePath, users.Author, cancellationToken: Ct));
        Assert.True(initial.GetProperty("seoScore").GetInt32() > 0);

        var savedPrefs = await ApiClient.SendAsync(site, "PUT", preferencesApi, prefs, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, savedPrefs.StatusCode);
        Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "PUT", preferencesApi, prefs, users.Author, cancellationToken: Ct)).StatusCode);
        var readPrefs = ApiClient.Json(await ApiClient.GetAsync(site, preferencesApi, users.Author, cancellationToken: Ct));
        Assert.False(readPrefs.GetProperty("inclusiveLanguage").GetBoolean());
        Assert.Equal(1, readPrefs.GetProperty("preferences").GetProperty("version").GetInt32());
        Assert.True(readPrefs.GetProperty("preferences").GetProperty("disableInclusiveLanguage").GetBoolean());
        Assert.False(ApiClient.Json(await ApiClient.GetAsync(site, preferencesApi, users.Admin, cancellationToken: Ct))
            .GetProperty("preferences").GetProperty("disableSeo").GetBoolean());
        var after = ApiClient.Json(await ApiClient.GetAsync(site, scorePath, users.Author, cancellationToken: Ct));
        Assert.Equal(initial.GetProperty("seoScore").GetInt32(), after.GetProperty("seoScore").GetInt32());
        Assert.Equal(initial.GetProperty("readabilityScore").GetInt32(), after.GetProperty("readabilityScore").GetInt32());

        var parser = new HtmlParser();
        var editPath = $"/admin/content/post/{post.Id.ToString(CultureInfo.InvariantCulture)}";
        using var authorEditor = await parser.ParseDocumentAsync((await ApiClient.GetAsync(site, editPath, users.Author, cancellationToken: Ct)).Body, Ct);
        using var adminEditor = await parser.ParseDocumentAsync((await ApiClient.GetAsync(site, editPath, users.Admin, cancellationToken: Ct)).Body, Ct);
        var authorPanel = Panel(authorEditor);
        Assert.False(authorPanel["data"]!["features"]!["seoAnalysis"]!.GetValue<bool>());
        Assert.False(authorPanel["data"]!["features"]!["readability"]!.GetValue<bool>());
        Assert.Null(authorPanel["prePublishModule"]);
        Assert.NotNull(Panel(adminEditor)["prePublishModule"]);

        var directory = ApiClient.Json(await ApiClient.GetAsync(site, Api + "/authors?search=author", users.Admin, cancellationToken: Ct));
        Assert.Equal(authorId, Assert.Single(directory.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64());
        var author = ApiClient.Json(await ApiClient.GetAsync(site, authorApi, users.Admin, cancellationToken: Ct));
        Assert.DoesNotContain("disableSeo", author.GetRawText(), StringComparison.Ordinal);
        var archiveUrl = author.GetProperty("archiveUrl").GetString()!;
        var archivePath = new Uri(archiveUrl).AbsolutePath;
        Assert.Contains(archiveUrl, (await site.SendAsync("/author-sitemap.xml", Ct)).Body, StringComparison.Ordinal);

        var profile = new
        {
            Version = 0,
            Title = "Articles by %%name%% %%sep%% %%sitename%%",
            Description = "Field notes and local guides.",
            NoIndex = true,
            Pronouns = "they/them",
            Profiles = new[] { "https://profiles.example.test/field-guide" },
        };
        var invalid = profile with { Profiles = ["/relative-profile"] };
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", authorApi, invalid, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", authorApi, profile, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "PUT", authorApi, profile, users.Admin, cancellationToken: Ct)).StatusCode);

        var archive = await site.SendAsync(archivePath, Ct);
        Assert.Equal(StatusCodes.Status200OK, archive.StatusCode);
        using var page = await parser.ParseDocumentAsync(archive.Body, Ct);
        Assert.Equal($"Articles by {author.GetProperty("name").GetString()} - SEO Workshop", page.Title);
        Assert.Equal(profile.Description, page.QuerySelector("meta[name=description]")?.GetAttribute("content"));
        Assert.Equal(["noindex", "follow"], Robots(page).Take(2));
        Assert.DoesNotContain(archiveUrl, (await site.SendAsync("/author-sitemap.xml", Ct)).Body, StringComparison.Ordinal);
        var graph = Graph(page);
        var person = Node(graph, "Person");
        var personId = person["@id"]!.GetValue<string>();
        Assert.Equal(personId, Node(graph, "ProfilePage")["mainEntity"]!["@id"]!.GetValue<string>());
        Assert.Equal(profile.Pronouns, person["pronouns"]!.GetValue<string>());
        Assert.Equal(profile.Profiles[0], Assert.Single(person["sameAs"]!.AsArray())!.GetValue<string>());

        var postUrl = await site.SendAsync("/field-guide", Ct);
        Assert.Equal(StatusCodes.Status200OK, postUrl.StatusCode);
        using var article = await parser.ParseDocumentAsync(postUrl.Body, Ct);
        Assert.Equal(["index", "follow"], Robots(article).Take(2));
        var articleGraph = Graph(article);
        Assert.Equal(personId, Node(articleGraph, "Article")["author"]!["@id"]!.GetValue<string>());
        Assert.Equal(profile.Pronouns, Node(articleGraph, "Person")["pronouns"]!.GetValue<string>());
        Assert.DoesNotContain("disableSeo", postUrl.Body, StringComparison.Ordinal);
        var publicUser = await ApiClient.GetAsync(site, $"/api/v1/users/{authorId.ToString(CultureInfo.InvariantCulture)}", users.Subscriber, cancellationToken: Ct);
        Assert.DoesNotContain("disableSeo", publicUser.Body, StringComparison.Ordinal);
        Assert.Equal(1, ApiClient.Json(await ApiClient.GetAsync(site, preferencesApi, users.Author, cancellationToken: Ct))
            .GetProperty("preferences").GetProperty("version").GetInt32());

        var reset = profile with { Version = 1, Title = "", Description = "", NoIndex = false };
        var resetResult = await ApiClient.SendAsync(site, "PUT", authorApi, reset, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, resetResult.StatusCode);
        var updated = ApiClient.Json(resetResult).GetProperty("updatedAt").GetDateTimeOffset();
        var map = (await site.SendAsync("/author-sitemap.xml", Ct)).Body;
        Assert.Contains(archiveUrl, map, StringComparison.Ordinal);
        Assert.Contains(updated.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture), map, StringComparison.Ordinal);
        using var restored = await parser.ParseDocumentAsync((await site.SendAsync(archivePath, Ct)).Body, Ct);
        Assert.Equal($"{author.GetProperty("name").GetString()} - SEO Workshop", restored.Title);

        const string socialApi = Api + "/author-social";
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, socialApi, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, Api + "/representatives", users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(authorId, Assert.Single(ApiClient.Json(await ApiClient.GetAsync(site, Api + "/representatives?search=author",
            users.Admin, cancellationToken: Ct)).GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64());
        var social = new { Version = 2, Social = new { X = "https://twitter.com/field_guide", Facebook = "https://www.facebook.com/field-guide" } };
        var wrongSite = new { Version = 2, Social = new { Facebook = "https://example.test/field-guide" } };
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", socialApi, wrongSite, users.Author, cancellationToken: Ct)).StatusCode);
        var socialResult = await ApiClient.SendAsync(site, "PUT", socialApi, social, users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, socialResult.StatusCode);
        Assert.Equal("@field_guide", ApiClient.Json(socialResult).GetProperty("social").GetProperty("x").GetString());
        Assert.Equal(StatusCodes.Status409Conflict, (await ApiClient.SendAsync(site, "PUT", authorApi, reset, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(3, ApiClient.Json(await ApiClient.GetAsync(site, authorApi, users.Admin, cancellationToken: Ct))
            .GetProperty("settings").GetProperty("version").GetInt32());

        var settings = JsonNode.Parse((await ApiClient.GetAsync(site, Api + "/settings", users.Admin, cancellationToken: Ct)).Body)!;
        settings["representation"] = "person";
        settings["representativeUserId"] = long.MaxValue;
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "PUT", Api + "/settings", settings, users.Admin, cancellationToken: Ct)).StatusCode);
        settings["representativeUserId"] = authorId;
        settings["representativeImage"] = "/portrait.png";
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Api + "/settings", settings, users.Admin, cancellationToken: Ct)).StatusCode);
        using var linked = await parser.ParseDocumentAsync((await site.SendAsync("/field-guide", Ct)).Body, Ct);
        var linkedGraph = Graph(linked);
        var linkedPerson = Node(linkedGraph, "Person");
        Assert.Equal(personId, linkedPerson["@id"]!.GetValue<string>());
        Assert.Equal(personId, Node(linkedGraph, "Article")["publisher"]!["@id"]!.GetValue<string>());
        Assert.Equal(personId, Node(linkedGraph, "WebSite")["publisher"]!["@id"]!.GetValue<string>());
        Assert.Contains(linkedPerson["sameAs"]!.AsArray(), node => node!.GetValue<string>() == "https://x.com/field_guide");
        Assert.Equal(SiteUrl + "/portrait.png", linkedPerson["image"]!["url"]!.GetValue<string>());
        Assert.Equal(social.Social.Facebook, linked.QuerySelector("meta[property='article:author']")?.GetAttribute("content"));
        Assert.Equal("@field_guide", linked.QuerySelector("meta[name='twitter:creator']")?.GetAttribute("content"));
        Assert.Equal("@field_guide", linked.QuerySelector("meta[name='twitter:site']")?.GetAttribute("content"));
    }

    private static JsonNode Panel(IHtmlDocument page) =>
        Assert.Single(JsonNode.Parse(page.QuerySelector("#np-editor-data")!.TextContent)!["panels"]!.AsArray())!;

    private static JsonArray Graph(IHtmlDocument page) =>
        JsonNode.Parse(page.QuerySelector("script[type='application/ld+json']")!.TextContent)!["@graph"]!.AsArray();

    private static string[] Robots(IHtmlDocument page) =>
        page.QuerySelector("meta[name=robots]")!.GetAttribute("content")!.Split(',', StringSplitOptions.TrimEntries);

    private static JsonNode Node(JsonArray graph, string type) =>
        Assert.Single(graph, node => node!["@type"]!.GetValue<string>() == type)!;
}
