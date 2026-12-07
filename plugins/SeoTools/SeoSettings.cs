using System.Text.Json.Serialization;
using NetPress.Contents;

namespace NetPress.Plugins.SeoTools;

internal sealed class SeoSettings
{
    public int Version { get; set; }
    public bool SetupComplete { get; set; }
    public SeoFeatures Features { get; set; } = new();
    public string Separator { get; set; } = "-";
    public string SiteName { get; set; } = "";
    public string AlternateName { get; set; } = "";
    public string Representation { get; set; } = "organization";
    public long? RepresentativeUserId { get; set; }
    public string RepresentativeImage { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Logo { get; set; } = "";
    public string DefaultImage { get; set; } = "";
    public string TwitterSite { get; set; } = "";
    public string[] Profiles { get; set; } = [];
    public Dictionary<string, string> Verification { get; set; } = new(StringComparer.Ordinal);
    public SeoRule Home { get; set; } = new() { Title = "%%sitename%% %%page%% %%sep%% %%sitedesc%%" };
    public Dictionary<string, SeoRule> ContentTypes { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, SeoRule> Taxonomies { get; set; } = new(StringComparer.Ordinal);
    public SeoRule Author { get; set; } = new() { PageType = "ProfilePage" };
    public SeoRule Date { get; set; } = new() { Index = false, PageType = "CollectionPage" };
    public SeoRule Search { get; set; } = new() { Title = "", Index = false, PageType = "SearchResultsPage" };
    public SeoRule NotFound { get; set; } = new() { Title = "", Index = false };
    public SeoRule Media { get; set; } = new() { Index = false };
    public bool AuthorArchive { get; set; } = true;
    public bool IndexEmptyAuthorArchive { get; set; }
    public bool DateArchive { get; set; } = true;
    public bool FormatArchive { get; set; } = true;
    public bool MediaPages { get; set; }
    public bool RestrictAdvanced { get; set; } = true;
    public bool NoIndexPaged { get; set; }
    public string BreadcrumbHome { get; set; } = "";
    public string BreadcrumbPrefix { get; set; } = "";
    public string BreadcrumbArchivePrefix { get; set; } = "";
    public string BreadcrumbSearchPrefix { get; set; } = "";
    public string BreadcrumbNotFound { get; set; } = "";
    public string BreadcrumbSeparator { get; set; } = "›";
    public bool BreadcrumbBoldLast { get; set; }
    public string BreadcrumbTaxonomy { get; set; } = "category";
    public string RssBefore { get; set; } = "";
    public string RssAfter { get; set; } = "%%POSTLINK%% — %%BLOGLINK%%";
    public string LlmsMode { get; set; } = "off";
    public long[] LlmsPages { get; set; } = [];
    public string RobotsRules { get; set; } = "";
    public bool DisableSearchFeeds { get; set; }
    public bool BlockAdsBot { get; set; }

    public SeoRule ForType(string type) => ContentTypes.GetValueOrDefault(type) ?? new SeoRule { ArticleType = type == "post" ? "Article" : "None" };

    public SeoRule ForTaxonomy(string taxonomy) => Taxonomies.GetValueOrDefault(taxonomy) ?? new SeoRule
    {
        Title = "%%term_title%% %%page%% %%sep%% %%sitename%%",
        Index = taxonomy is not (PostFormats.Taxonomy or "post_format"),
        PageType = "CollectionPage",
    };
}

internal sealed class SeoFeatures
{
    public bool SeoAnalysis { get; set; } = true;
    public bool Readability { get; set; } = true;
    public bool InclusiveLanguage { get; set; }
    public bool TextLinkCounter { get; set; } = true;
    public bool OpenGraph { get; set; } = true;
    public bool Twitter { get; set; } = true;
    public bool MetaKeywords { get; set; }
    public bool Schema { get; set; } = true;
    public bool SchemaAggregation { get; set; }
    public bool Sitemap { get; set; } = true;
    public bool MetadataApi { get; set; } = true;
    public bool Breadcrumbs { get; set; } = true;

    public SeoFeatures WithPreferences(SeoAnalysisPreferences preferences)
    {
        var visible = (SeoFeatures)MemberwiseClone();
        visible.SeoAnalysis &= !preferences.DisableSeo;
        visible.Readability &= !preferences.DisableReadability;
        visible.InclusiveLanguage &= !preferences.DisableInclusiveLanguage;
        return visible;
    }
}

internal sealed class SeoRule
{
    public string Title { get; set; } = "%%title%% %%page%% %%sep%% %%sitename%%";
    public string Description { get; set; } = "";
    public string Keywords { get; set; } = "";
    public bool Index { get; set; } = true;
    public bool Controls { get; set; } = true;
    public string PageType { get; set; } = "WebPage";
    public string ArticleType { get; set; } = "None";
    public string SocialTitle { get; set; } = "";
    public string SocialDescription { get; set; } = "";
    public string SocialImage { get; set; } = "";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SeoSettings))]
[JsonSerializable(typeof(SeoEditorData))]
[JsonSerializable(typeof(SeoBulkRequest))]
[JsonSerializable(typeof(SeoImportRequest))]
[JsonSerializable(typeof(SeoAssessment))]
[JsonSerializable(typeof(SeoAssessmentDependency))]
[JsonSerializable(typeof(SeoAssessmentInput))]
[JsonSerializable(typeof(SeoTermEditorData))]
[JsonSerializable(typeof(SeoTermAssessmentInput))]
[JsonSerializable(typeof(SeoTermAssessment))]
[JsonSerializable(typeof(SeoAccountDocument))]
[JsonSerializable(typeof(SeoAnalysisPreferences))]
[JsonSerializable(typeof(SeoPreferencePage))]
[JsonSerializable(typeof(SeoAuthorProfile))]
[JsonSerializable(typeof(SeoAuthorEntry))]
[JsonSerializable(typeof(SeoAuthorDirectory))]
[JsonSerializable(typeof(SeoAuthorChoice))]
[JsonSerializable(typeof(SeoAuthorSocial))]
[JsonSerializable(typeof(SeoLinkCounts))]
internal sealed partial class SeoJson : JsonSerializerContext;

internal sealed class SeoEditorData
{
    public SeoFeatures Features { get; set; } = new();
    public SeoRule Rule { get; set; } = new();
    public string Separator { get; set; } = "-";
    public string SiteName { get; set; } = "";
    public string SiteDescription { get; set; } = "";
    public string SiteLocale { get; set; } = "";
    public string DefaultImage { get; set; } = "";
    public bool AllowAdvanced { get; set; }
    public bool SiteIndexable { get; set; } = true;
    public bool RecentDefaultTitles { get; set; }
    public bool RecentDefaultDescriptions { get; set; }
    public Dictionary<string, string> PrimaryFields { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class SeoTermEditorData
{
    public string AssessmentUrl { get; set; } = "";
    public SeoFeatures Features { get; set; } = new();
    public string Locale { get; set; } = "";
    public string SiteName { get; set; } = "";
    public SeoTermAssessment Initial { get; set; } = new();
}

internal sealed class SeoTermAssessmentInput
{
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Description { get; set; } = "";
    public string SeoTitle { get; set; } = "";
    public string SeoDescription { get; set; } = "";
    public string Keyphrase { get; set; } = "";
    public string? Index { get; set; }
}

internal sealed class SeoTermAssessment
{
    public SeoAssessment Assessment { get; set; } = new();
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string? Url { get; set; }
    public bool Indexable { get; set; }
}
