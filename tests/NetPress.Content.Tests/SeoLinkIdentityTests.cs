using System.Globalization;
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
using NetPress.Plugins.SeoTools;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

public sealed class SeoLinkIdentityTests
{
    private const string Api = "/api/netpress.seo-tools/v1";
    private const string SiteUrl = "https://seo-link-identity.example.test";
    private const string PrimaryCategory = "seo_primary_category";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 正文内链随内容发布更新且主分类决定固定链接和面包屑()
    {
        TypePluginSource.Entry[] plugins = [typeof(PostsPlugin), typeof(SeoPlugin), new(typeof(SeoToolsPlugin), Origin: PluginOrigin.Development)];
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(plugins, cancellationToken: Ct);
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("Link workshop", SiteUrl, "en-US", "UTC", cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var bootstrap = await ApiClient.GetAsync(site, Api + "/bootstrap", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, bootstrap.StatusCode);
        Assert.True(ApiClient.Json(bootstrap).GetProperty("settings").GetProperty("features").GetProperty("textLinkCounter").GetBoolean());

        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var router = services.GetRequiredService<IPermalinkRouter>();
        var permalinks = new PermalinkSettings("/%category%/%postname%/", null, null);
        await site.Settings.SaveAsync(PermalinkSettings.Key, PermalinkSettingsProvider.ToJson(permalinks), null, Ct);
        services.GetRequiredService<PermalinkSettingsProvider>().Refresh();

        var fallback = Assert.IsType<Term>((await site.Terms.SaveAsync(new TermDraft("category") { Name = "General guides", Slug = "general-guides" }, Ct)).Term);
        var featured = Assert.IsType<Term>((await site.Terms.SaveAsync(new TermDraft("category") { Name = "Field notes", Slug = "field-notes" }, Ct)).Term);
        var target = await SaveAsync(new ContentDraft("post")
        {
            Title = "Target guide",
            Slug = "target-guide",
            Status = ContentStatus.Published,
            Terms = Categories(fallback.Id, featured.Id),
            Fields = SelectCategory(featured.Id),
        });
        Assert.Equal(featured.Id, target.Fields[PrimaryCategory].GetInt64());
        Assert.Equal("/field-notes/target-guide/", router.PermalinkFor(target));
        await AssertBreadcrumbAsync(target, featured);

        var source = await SaveAsync(new ContentDraft("post")
        {
            AuthorId = users.Author.GetUserId(),
            Title = "Source guide",
            Slug = "source-guide",
            Status = ContentStatus.Published,
            Terms = Categories(featured.Id),
            AllowUnfilteredHtml = true,
            Body = Markup("""
                <p><a href="../target-guide/?utm_source=notes#section">Relative target</a>
                <a href="https://seo-link-identity.example.test/field-notes/target-guide/">Same target</a>
                <a href="/missing-guide">Unresolved local link</a>
                <a href="https://example.net/field-notes/target-guide/">External link</a>
                <a href="/field-notes/source-guide/">Current article</a>
                <a href="#section">Fragment</a>
                <img src="/field-notes/target-guide/" alt="Image source"></p>
                """),
        });
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, LinkPath(source), cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, LinkPath(source), users.Subscriber, cancellationToken: Ct)).StatusCode);
        var sourceCounts = await ApiClient.GetAsync(site, LinkPath(source), users.Author, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, sourceCounts.StatusCode);
        Assert.Equal(3, ApiClient.Json(sourceCounts).GetProperty("outgoing").GetInt32());
        await AssertCountsAsync(target, outgoing: 0, incoming: 2);

        source = await SaveAsync(source.ToDraft() with
        {
            AllowUnfilteredHtml = true,
            Body = Markup("""<p><a href="../target-guide/">One target link</a></p>"""),
        });
        await AssertCountsAsync(source, outgoing: 1, incoming: 0);
        await AssertCountsAsync(target, outgoing: 0, incoming: 1);

        target = await SaveAsync(target.ToDraft() with { Slug = "renamed-target-guide" });
        Assert.Equal("/field-notes/renamed-target-guide/", router.PermalinkFor(target));
        await AssertCountsAsync(target, outgoing: 0, incoming: 1);

        // 旧地址重新分配后，以现有单篇为准。
        var replacement = await SaveAsync(new ContentDraft("post")
        {
            Title = "Replacement guide",
            Slug = "target-guide",
            Status = ContentStatus.Published,
            Terms = Categories(featured.Id),
        });
        await AssertCountsAsync(target, outgoing: 0, incoming: 0);
        await AssertCountsAsync(replacement, outgoing: 0, incoming: 1);

        foreach (var status in new[] { ContentStatus.Draft, ContentStatus.Private })
        {
            source = await SaveAsync(source.ToDraft() with { Status = status });
            await AssertCountsAsync(source, outgoing: null, incoming: null);
            await AssertCountsAsync(replacement, outgoing: 0, incoming: 0);
            source = await SaveAsync(source.ToDraft() with { Status = ContentStatus.Published });
            await AssertCountsAsync(replacement, outgoing: 0, incoming: 1);
        }

        target = await SaveAsync(target.ToDraft() with { Terms = Categories(fallback.Id) });
        Assert.False(target.Fields.ContainsKey(PrimaryCategory));
        Assert.Equal("/general-guides/renamed-target-guide/", router.PermalinkFor(target));
        await AssertBreadcrumbAsync(target, fallback);

        target = await SaveAsync(target.ToDraft() with { Terms = Categories(fallback.Id, featured.Id), Fields = SelectCategory(long.MaxValue) });
        Assert.False(target.Fields.ContainsKey(PrimaryCategory));
        Assert.Equal("/general-guides/renamed-target-guide/", router.PermalinkFor(target));
        await AssertBreadcrumbAsync(target, fallback);

        async Task<Content> SaveAsync(ContentDraft draft) =>
            Assert.IsType<Content>((await site.Content.SaveAsync(draft, Ct)).Content);

        async Task AssertCountsAsync(Content content, int? outgoing, long? incoming)
        {
            var response = await ApiClient.GetAsync(site, LinkPath(content), users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            var json = ApiClient.Json(response);
            var readOutgoing = json.GetProperty("outgoing");
            var readIncoming = json.GetProperty("incoming");
            Assert.Equal(outgoing, readOutgoing.ValueKind == JsonValueKind.Null ? null : readOutgoing.GetInt32());
            Assert.Equal(incoming, readIncoming.ValueKind == JsonValueKind.Null ? null : readIncoming.GetInt64());
        }

        async Task AssertBreadcrumbAsync(Content content, Term term)
        {
            var response = await site.SendAsync(router.PermalinkFor(content)!, Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            using var document = new HtmlParser().ParseDocument(response.Body);
            if (content.Fields.ContainsKey(PrimaryCategory))
                Assert.Contains(term.Name, document.Title, StringComparison.Ordinal);
            else
                Assert.Equal(content.Title, document.Title);
            Assert.Equal(document.Title, document.QuerySelector("meta[property='og:title']")?.GetAttribute("content"));
            var schema = Assert.Single(document.QuerySelectorAll("script[type='application/ld+json']"));
            using var graph = JsonDocument.Parse(schema.TextContent);
            var trail = Assert.Single(graph.RootElement.GetProperty("@graph").EnumerateArray(),
                static node => node.GetProperty("@type").GetString() == "BreadcrumbList");
            var items = trail.GetProperty("itemListElement").EnumerateArray().ToArray();
            Assert.Equal(3, items.Length);
            Assert.Equal(term.Name, items[1].GetProperty("name").GetString());
            Assert.Equal(SiteUrl + router.TermArchiveFor("category", term.Slug), items[1].GetProperty("item").GetString());
        }
    }

    private static string LinkPath(Content content) => string.Create(CultureInfo.InvariantCulture, $"{Api}/links/{content.Id}");

    private static BlockTree Markup(string html) => new()
    {
        Blocks = [new Block { Type = "core/html", Attrs = JsonSerializer.SerializeToElement(new { html }) }],
    };

    private static Dictionary<string, IReadOnlyList<long>> Categories(params long[] ids) => new(StringComparer.Ordinal) { ["category"] = ids };

    private static Dictionary<string, JsonElement> SelectCategory(long id) => new(StringComparer.Ordinal)
    {
        [PrimaryCategory] = JsonSerializer.SerializeToElement(id),
        ["seo_title"] = JsonSerializer.SerializeToElement("%%title%% %%sep%% %%primary_category%%"),
    };
}
