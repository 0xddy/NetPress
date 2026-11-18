using System.Text.Json;
using NetPress.Contents;
using NetPress.Contents.Fields;

namespace NetPress.Plugins.SeoTools;

internal static class SeoFields
{
    public const string Title = "seo_title";
    public const string Description = "seo_description";
    public const string Keyphrase = "seo_focus_keyphrase";
    public const string Index = "seo_index";
    public const string Follow = "seo_follow";
    public const string Robots = "seo_robots";
    public const string Canonical = "seo_canonical";
    public const string Breadcrumb = "seo_breadcrumb";
    public const string Cornerstone = "seo_cornerstone";
    public const string OpenGraphTitle = "seo_og_title";
    public const string OpenGraphDescription = "seo_og_description";
    public const string OpenGraphImage = "seo_og_image";
    public const string TwitterTitle = "seo_twitter_title";
    public const string TwitterDescription = "seo_twitter_description";
    public const string TwitterImage = "seo_twitter_image";
    public const string PageType = "seo_schema_page";
    public const string ArticleType = "seo_schema_article";

    public static readonly string[] Pages = ["WebPage", "ItemPage", "AboutPage", "FAQPage", "QAPage", "ProfilePage", "ContactPage", "CollectionPage", "MedicalWebPage", "CheckoutPage", "SearchResultsPage", "RealEstateListing"];
    public static readonly string[] Articles = ["None", "Article", "BlogPosting", "NewsArticle", "AdvertiserContentArticle", "SatiricalArticle", "ScholarlyArticle", "TechArticle", "Report", "SocialMediaPosting"];
    public static readonly string[] Directives = ["noimageindex", "noarchive", "nosnippet"];
    public static readonly string[] Advanced = [Index, Follow, Robots, Canonical, Breadcrumb];
    public static readonly string[] All = [Title, Description, Keyphrase, Index, Follow, Robots, Canonical, Breadcrumb, Cornerstone,
        OpenGraphTitle, OpenGraphDescription, OpenGraphImage, TwitterTitle, TwitterDescription, TwitterImage, PageType, ArticleType];

    public static void Declare(FieldsBuilder fields)
    {
        fields.Text(Title, "SEO title", maxLength: 300)
            .Textarea(Description, "Meta description", maxLength: 1000)
            .Text(Keyphrase, "Focus keyphrase", indexed: true, maxLength: 120)
            .Select(Index, "Search engine indexing", ["inherit", "index", "noindex"], indexed: true)
            .Select(Follow, "Follow links", ["follow", "nofollow"])
            .Select(Robots, "Additional robots directives", Directives, multiple: true)
            .Text(Canonical, "Canonical URL", maxLength: 2048)
            .Text(Breadcrumb, "Breadcrumb title", maxLength: 150)
            .Boolean(Cornerstone, "Cornerstone content", indexed: true)
            .Text(OpenGraphTitle, "Open Graph title", maxLength: 300)
            .Textarea(OpenGraphDescription, "Open Graph description", maxLength: 1000)
            .Text(OpenGraphImage, "Open Graph image URL", maxLength: 2048)
            .Text(TwitterTitle, "X title", maxLength: 300)
            .Textarea(TwitterDescription, "X description", maxLength: 1000)
            .Text(TwitterImage, "X image URL", maxLength: 2048)
            .Select(PageType, "Page schema type", ["inherit", .. Pages])
            .Select(ArticleType, "Article schema type", ["inherit", .. Articles]);
    }

    public static bool Indexable(IReadOnlyDictionary<string, JsonElement>? fields, SeoRule rule) => fields?.GetText(Index) switch
    {
        "index" => true,
        "noindex" => false,
        _ => rule.Index,
    };
}
