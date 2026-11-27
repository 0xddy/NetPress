using NetPress.Blocks;
using NetPress.Contents;

namespace NetPress.Plugins.SeoTools;

internal sealed class SeoAssessmentInput
{
    private long? _featuredMediaId;
    private string? _featuredImageUrl;
    private string? _featuredImageAlt;
    private string? _excerpt;
    private string? _template;

    public long Id { get; set; }
    public string Type { get; set; } = "";
    public string Title { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Locale { get; set; } = "";
    public string SeoTitle { get; set; } = "";
    public string Description { get; set; } = "";
    public string Keyphrase { get; set; } = "";
    public bool Cornerstone { get; set; }
    public BlockTree Body { get; set; } = BlockTree.Empty;
    public long? FeaturedMediaId
    {
        get => _featuredMediaId;
        set { _featuredMediaId = value; HasFeaturedMediaId = true; }
    }
    internal bool HasFeaturedMediaId { get; private set; }
    public string? FeaturedImageUrl
    {
        get => _featuredImageUrl;
        set { _featuredImageUrl = value; HasFeaturedImageUrl = true; }
    }
    internal bool HasFeaturedImageUrl { get; private set; }
    public string? FeaturedImageAlt
    {
        get => _featuredImageAlt;
        set { _featuredImageAlt = value; HasFeaturedImageAlt = true; }
    }
    internal bool HasFeaturedImageAlt { get; private set; }
    public string? Excerpt
    {
        get => _excerpt;
        set { _excerpt = value; HasExcerpt = true; }
    }
    internal bool HasExcerpt { get; private set; }
    public string? Template
    {
        get => _template;
        set { _template = value; HasTemplate = true; }
    }
    internal bool HasTemplate { get; private set; }

    public static SeoAssessmentInput From(Content content) => new()
    {
        Id = content.Id,
        Type = content.Type,
        Title = content.Title,
        Slug = content.Slug,
        Locale = content.Locale,
        SeoTitle = content.Fields.GetText(SeoFields.Title) ?? "",
        Description = content.Fields.GetText(SeoFields.Description) ?? "",
        Keyphrase = content.Fields.GetText(SeoFields.Keyphrase) ?? "",
        Cornerstone = content.Fields.GetBoolean(SeoFields.Cornerstone) == true,
        Body = content.Body,
        FeaturedMediaId = content.FeaturedMediaId,
        FeaturedImageUrl = content.FeaturedImageUrl,
        FeaturedImageAlt = content.FeaturedImageAlt,
        Excerpt = content.Excerpt,
        Template = content.Template,
    };
}

internal sealed class SeoAssessment
{
    public int Algorithm { get; set; }
    public int ContentVersion { get; set; }
    public int SeoScore { get; set; }
    public int ReadabilityScore { get; set; }
    public SeoAssessmentCheck[] Seo { get; set; } = [];
    public SeoAssessmentCheck[] Readability { get; set; } = [];
    public SeoAssessmentCheck[] Images { get; set; } = [];

    public string SeoLevel => Level(SeoScore);
    public string ReadabilityLevel => Level(ReadabilityScore);

    public static string Level(int score) => score switch
    {
        >= 71 => "good",
        >= 41 => "ok",
        > 0 => "bad",
        _ => "unscored",
    };
}

internal sealed class SeoAssessmentCheck
{
    public string Code { get; set; } = "";
    public int Score { get; set; }
    public int Count { get; set; }

    public static SeoAssessmentCheck Create(string code, int score, int count = 0) => new()
    {
        Code = code,
        Score = score,
        Count = count,
    };
}
