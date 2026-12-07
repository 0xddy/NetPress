using System.Text.Json;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Localization;

namespace NetPress.Plugins.SeoTools;

internal static class SeoFields
{
    public const string Title = "seo_title";
    public const string Description = "seo_description";
    public const string Keywords = "seo_keywords";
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

    public static readonly string[] Pages = [I18n.Mark("WebPage"), I18n.Mark("ItemPage"), I18n.Mark("AboutPage"), I18n.Mark("FAQPage"),
        I18n.Mark("QAPage"), I18n.Mark("ProfilePage"), I18n.Mark("ContactPage"), I18n.Mark("CollectionPage"), I18n.Mark("MedicalWebPage"),
        I18n.Mark("CheckoutPage"), I18n.Mark("SearchResultsPage"), I18n.Mark("RealEstateListing")];
    public static readonly string[] Articles = ["None", I18n.Mark("Article"), I18n.Mark("BlogPosting"), I18n.Mark("NewsArticle"),
        I18n.Mark("AdvertiserContentArticle"), I18n.Mark("SatiricalArticle"), I18n.Mark("ScholarlyArticle"), I18n.Mark("TechArticle"),
        I18n.Mark("Report"), I18n.Mark("SocialMediaPosting")];
    public static readonly string[] Directives = ["noimageindex", "noarchive", "nosnippet"];
    public static readonly string[] Advanced = [Index, Follow, Robots, Canonical, Breadcrumb];
    public static readonly string[] All = [Title, Description, Keywords, Keyphrase, Index, Follow, Robots, Canonical, Breadcrumb, Cornerstone,
        OpenGraphTitle, OpenGraphDescription, OpenGraphImage, TwitterTitle, TwitterDescription, TwitterImage, PageType, ArticleType];
    private static readonly string SiteDefault = I18n.Mark("Use site default");

    public static void Declare(FieldsBuilder fields)
    {
        fields.Text(Title, "SEO title", maxLength: 300)
            .Textarea(Description, "Meta description", maxLength: 1000)
            .Text(Keywords, "Meta keywords", maxLength: 300)
            .Text(Keyphrase, "Focus keyphrase", indexed: true, maxLength: 120)
            .Add(Choice(Index, "Search engine indexing", [("inherit", SiteDefault), ("index", I18n.Mark("Allow indexing")), ("noindex", I18n.Mark("Prevent indexing"))], indexed: true))
            .Add(Choice(Follow, "Follow links", [("follow", I18n.Mark("Follow links")), ("nofollow", I18n.Mark("Do not follow links"))]))
            .Add(Choice(Robots, "Additional robots directives", [("noimageindex", I18n.Mark("Do not index images")),
                ("noarchive", I18n.Mark("Do not store a cached copy")), ("nosnippet", I18n.Mark("Do not show a text snippet"))], multiple: true))
            .Text(Canonical, "Canonical URL", maxLength: 2048)
            .Text(Breadcrumb, "Breadcrumb title", maxLength: 150)
            .Boolean(Cornerstone, "Cornerstone content", indexed: true)
            .Text(OpenGraphTitle, "Open Graph title", maxLength: 300)
            .Textarea(OpenGraphDescription, "Open Graph description", maxLength: 1000)
            .Text(OpenGraphImage, "Open Graph image URL", maxLength: 2048)
            .Text(TwitterTitle, "X title", maxLength: 300)
            .Textarea(TwitterDescription, "X description", maxLength: 1000)
            .Text(TwitterImage, "X image URL", maxLength: 2048)
            .Add(Choice(PageType, "Page schema type", [("inherit", SiteDefault), .. Pages.Select(static value => (value, value))]))
            .Add(Choice(ArticleType, "Article schema type", [("inherit", SiteDefault),
                .. Articles.Select(static value => (value, value == "None" ? I18n.Mark("No article schema") : value))]));
    }

    private static FieldDefinition Choice(string name, string label, IReadOnlyList<(string Value, string Label)> options, bool indexed = false, bool multiple = false) => new()
    {
        Name = name,
        Label = label,
        Type = FieldTypes.Select,
        Indexed = indexed,
        Settings = JsonSerializer.SerializeToElement(new SelectSettings
        {
            Options = options.Select(static option => option.Value).ToArray(),
            Labels = options.ToDictionary(static option => option.Value, static option => option.Label, StringComparer.Ordinal),
            Multiple = multiple,
        }, FieldJsonContext.Default.SelectSettings),
    };

    public static bool Indexable(IReadOnlyDictionary<string, JsonElement>? fields, SeoRule rule) => fields?.GetText(Index) switch
    {
        "index" => true,
        "noindex" => false,
        _ => rule.Index,
    };
}
