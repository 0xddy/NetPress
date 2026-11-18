using System.Globalization;
using System.Text.Json.Nodes;
using NetPress.Contents;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Plugins.SeoTools;

internal sealed record SeoGraphFacts(string Url, string Title, string? Description, string SiteName, string Publisher,
    string? Logo, string? Image, User? Author, IReadOnlyList<SeoCrumb> Trail);

/// <summary>把站点、页面及其从属节点连接成一份 Schema.org 图。</summary>
internal static class SeoGraph
{
    public static string Build(SiteInfo site, SeoSettings settings, SeoPage page, SeoRule rule, SeoGraphFacts facts)
    {
        var root = site.Absolute("/");
        var siteId = root + "#website";
        var publisherId = root + "#publisher";
        var pageId = facts.Url + "#webpage";
        var publisher = Node(settings.Representation == "person" ? "Person" : "Organization", publisherId);
        publisher["name"] = facts.Publisher;
        publisher["url"] = root;
        if (facts.Logo is { } logo)
            publisher[settings.Representation == "person" ? "image" : "logo"] = new JsonObject { ["@type"] = "ImageObject", ["url"] = logo };
        var profiles = settings.Profiles.Select(profile => SeoText.Url(site, profile)).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (profiles.Length > 0)
            publisher["sameAs"] = new JsonArray([.. profiles.Select(static profile => (JsonNode?)JsonValue.Create(profile))]);

        var website = Node("WebSite", siteId);
        website["url"] = root;
        website["name"] = facts.SiteName;
        website["publisher"] = Reference(publisherId);
        website["inLanguage"] = site.Locale;
        Add(website, "alternateName", SeoText.Plain(settings.AlternateName));
        Add(website, "description", SeoText.Plain(site.Description));

        var fields = page.Content?.Fields ?? page.Term?.Fields;
        var pageType = fields?.GetText(SeoFields.PageType);
        var webPage = Node(SeoFields.Pages.Contains(pageType, StringComparer.Ordinal) ? pageType! : rule.PageType, pageId);
        webPage["url"] = facts.Url;
        webPage["name"] = facts.Title;
        webPage["isPartOf"] = Reference(siteId);
        webPage["inLanguage"] = page.Content?.Locale ?? site.Locale;
        Add(webPage, "description", facts.Description);

        var graph = new JsonArray(website, publisher, webPage);
        AddImage(graph, webPage, facts);
        AddTrail(graph, webPage, facts);
        var structure = page.Content is { } value && !page.Route.PostsPage ? SeoStructuredBlocks.Read(value.Body) : SeoStructuredBlocks.StructuredContent.Empty;
        AddStructuredContent(graph, webPage, facts.Url, structure, site);

        var articleType = fields?.GetText(SeoFields.ArticleType);
        if (!SeoFields.Articles.Contains(articleType, StringComparer.Ordinal))
            articleType = rule.ArticleType;
        if (page.Content is { } article && !page.Route.PostsPage && articleType != "None" && articleType is not null)
            AddArticle(graph, webPage, article, articleType, facts, publisherId);

        return new JsonObject { ["@context"] = "https://schema.org", ["@graph"] = graph }.ToJsonString();
    }

    private static void AddImage(JsonArray graph, JsonObject page, SeoGraphFacts facts)
    {
        if (facts.Image is not { } source)
            return;
        var id = facts.Url + "#primaryimage";
        var image = Node("ImageObject", id);
        image["url"] = source;
        graph.Add(image);
        page["primaryImageOfPage"] = Reference(id);
    }

    private static void AddTrail(JsonArray graph, JsonObject page, SeoGraphFacts facts)
    {
        if (facts.Trail.Count <= 1)
            return;
        var id = facts.Url + "#breadcrumb";
        var breadcrumb = Node("BreadcrumbList", id);
        breadcrumb["itemListElement"] = new JsonArray([.. facts.Trail.Select((crumb, position) => (JsonNode)new JsonObject
        {
            ["@type"] = "ListItem", ["position"] = position + 1, ["name"] = crumb.Name, ["item"] = crumb.Url,
        })]);
        graph.Add(breadcrumb);
        page["breadcrumb"] = Reference(id);
    }

    private static void AddArticle(JsonArray graph, JsonObject page, Content content, string articleType, SeoGraphFacts facts, string publisherId)
    {
        var id = facts.Url + "#article";
        var article = Node(articleType, id);
        article["headline"] = content.Title;
        article["mainEntityOfPage"] = Reference(facts.Url + "#webpage");
        article["publisher"] = Reference(publisherId);
        article["inLanguage"] = content.Locale;
        Add(article, "datePublished", content.PublishedAt?.ToString("O", CultureInfo.InvariantCulture));
        article["dateModified"] = content.UpdatedAt.ToString("O", CultureInfo.InvariantCulture);
        if (facts.Image is not null)
            article["image"] = Reference(facts.Url + "#primaryimage");
        if (facts.Author is { } author)
            article["author"] = new JsonObject { ["@type"] = "Person", ["name"] = author.DisplayName };
        graph.Add(article);
        page["about"] = Reference(id);
    }

    private static void AddStructuredContent(JsonArray graph, JsonObject page, string url, SeoStructuredBlocks.StructuredContent structure, SiteInfo site)
    {
        if (structure.Faq.Count > 0)
        {
            if (page["@type"]?.GetValue<string>() != "FAQPage")
                page["@type"] = new JsonArray(JsonValue.Create(page["@type"]!.GetValue<string>()), JsonValue.Create("FAQPage"));
            page["mainEntity"] = new JsonArray([.. structure.Faq.Select(static item => (JsonNode)new JsonObject
            {
                ["@type"] = "Question", ["name"] = item.Title,
                ["acceptedAnswer"] = new JsonObject { ["@type"] = "Answer", ["text"] = item.Text },
            })]);
        }
        if (structure.Steps.Count > 0)
        {
            var howTo = Node("HowTo", url + "#how-to");
            howTo["name"] = structure.HowToTitle ?? page["name"]?.GetValue<string>();
            howTo["isPartOf"] = Reference(url + "#webpage");
            Add(howTo, "description", structure.HowToDescription);
            if (structure.EstimatedMinutes is { } minutes)
                howTo["totalTime"] = SeoStructuredBlocks.IsoDuration(minutes);
            howTo["step"] = new JsonArray([.. structure.Steps.Select((item, position) => HowToStep(item, position + 1, site))]);
            graph.Add(howTo);
        }
    }

    private static JsonObject HowToStep(SeoStructuredBlocks.Entry item, int position, SiteInfo site)
    {
        var step = new JsonObject { ["@type"] = "HowToStep", ["position"] = position, ["name"] = item.Title, ["text"] = item.Text };
        if (item.ImageUrl(site) is { } image)
            step["image"] = new JsonObject { ["@type"] = "ImageObject", ["url"] = image, ["caption"] = item.AlternativeText };
        return step;
    }

    private static JsonObject Node(string type, string id) => new() { ["@type"] = type, ["@id"] = id };
    private static JsonObject Reference(string id) => new() { ["@id"] = id };
    private static void Add(JsonObject node, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            node[key] = value;
    }
}
