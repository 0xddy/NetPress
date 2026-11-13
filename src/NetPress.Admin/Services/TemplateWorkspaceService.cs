using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Localization;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Services;

internal sealed record WorkspaceTemplate(ThemeFile File, string Name, string Title, string? SampleKind, string? Description)
{
    internal ThemeFile? Origin { get; init; }
    internal long? AuthorId { get; init; }
    internal string? AuthorName { get; init; }
    internal string? SingleType { get; init; }
    internal string? SingleTarget { get; init; }
    internal string? CustomTaxonomy { get; init; }
    internal string? TermTarget { get; init; }
    internal IReadOnlySet<string>? TaxonomyTemplates { get; init; }
    internal bool UseSingleCanvasExamples => SingleType is not null;
    internal bool StockDirectoryExamples { get; init; }
    internal bool DirectoryUsesExamples => RequiresAssignment || StockDirectoryExamples;
    internal bool RequiresAssignment => SingleType is null && CustomTaxonomy is null &&
        SampleKind is not (null or "index" or "home" or "archive" or "type-archive" or "post-format" or "404" or "category" or "tag" or "date" or "author" or "search") &&
        Name is not ("single" or "single-post" or "single-page" or "page");
}

internal sealed class TemplateWorkspaceService(
    IThemeCatalog themes,
    IThemeFileCatalog files,
    IContentStore content,
    IPermalinkRouter router,
    IStringLocalizer translator,
    IContentTypeRegistry types,
    ITaxonomyRegistry taxonomies,
    IStringLocalizerFactory localizers,
    ISiteOptions? options = null,
    IVisualTemplateSource? visuals = null,
    AdminContext? admin = null,
    ITermStore? terms = null,
    IUserDirectory? users = null,
    IThemeTranslations? themeTranslations = null)
{
    private const string Prefix = "templates/";
    internal static readonly IReadOnlyList<string> DirectoryQueryKeys =
        ["view", "source", "sort", "dir", "density", "q", "page", "pageSize", "previewWidth", "hidePreview", "showPreview", "hideAuthor", "hideDescription", "selected", "authorFilter", "author", "authorOperator"];

    internal static bool IsAuthorKey(string? value) => value is "theme" or "parent" or "core" or "custom" || IsUserAuthorKey(value);

    internal static bool IsUserAuthorKey(string? value) => value?.StartsWith("author-", StringComparison.Ordinal) == true &&
        long.TryParse(value.AsSpan("author-".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0;

    internal static string PreviewUrl(string path) => Endpoints.TemplateWorkspacePreviewPipeline.Path + QueryString.Create("path", path);

    internal static string DirectoryPreviewUrl(WorkspaceTemplate template) =>
        PreviewUrl(template.File.Path) + (template.DirectoryUsesExamples ? "&examples=1" : "");

    public async Task<IReadOnlyList<WorkspaceTemplate>?> ListAsync(string theme, CancellationToken ct)
    {
        if (themes.Find(theme) is not { } manifest)
            return null;

        var available = (await files.ListAsync(theme, ct)).Where(IsPageTemplate).ToDictionary(file => file.Path, StringComparer.Ordinal);
        var names = available.Keys.Select(static path => Path.GetFileNameWithoutExtension(path)).ToHashSet(StringComparer.Ordinal);
        var entries = new List<WorkspaceTemplate>();
        var authors = new Dictionary<long, User?>();
        foreach (var file in available.Values)
        {
            var origin = await FindOriginAsync(theme, file, available, ct);
            var entry = Describe(file, manifest) with { Origin = origin };
            if (entry.CustomTaxonomy is not null && entry.TermTarget is null)
                entry = entry with { TaxonomyTemplates = names };
            if (file.Path.EndsWith(".json", StringComparison.Ordinal) && visuals is not null && admin?.Descriptor.Theme == theme &&
                await visuals.ReadAsync(file.Path, ct) is { } document)
            {
                var kind = document.ContentTypes.Contains("page", StringComparer.Ordinal) ? "page" : document.ContentTypes is [var first, ..] ? first : null;
                entry = entry with
                {
                    Title = document.Title is { Length: > 0 } title ? title : entry.Title,
                    SampleKind = entry.SampleKind ?? kind,
                    Description = document.Description ?? entry.Description,
                };
                if (origin is null && document.AuthorId is { } authorId && users is not null)
                {
                    if (!authors.TryGetValue(authorId, out var author))
                        authors[authorId] = author = await users.GetAsync(authorId, ct);
                    if (author is not null)
                        entry = entry with { AuthorId = authorId, AuthorName = author.DisplayName };
                }
            }
            entries.Add(entry);
        }
        return [.. entries.OrderBy(static entry => entry.File.Layer).ThenBy(static entry => entry.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    private async Task<ThemeFile?> FindOriginAsync(string theme, ThemeFile file, IReadOnlyDictionary<string, ThemeFile> available, CancellationToken ct)
    {
        if (!file.Overridden || await files.ReadAsync(theme, file.Path, ct) is not null)
            return file;
        var extension = file.Path.EndsWith(".json", StringComparison.Ordinal) ? ".liquid" : ".json";
        var sibling = available.GetValueOrDefault(Path.ChangeExtension(file.Path, extension));
        return sibling is not null && (!sibling.Overridden || await files.ReadAsync(theme, sibling.Path, ct) is not null) ? sibling : null;
    }

    public async Task<(PathString Path, QueryString Query, Content? Content)?> SampleAsync(WorkspaceTemplate template, CancellationToken ct)
    {
        var kind = template.SampleKind;
        if (kind is null)
            return null;
        if (template.RequiresAssignment)
            return await AssignedSampleAsync(template.Name, kind, ct);
        if (kind == "index")
            return (router.FrontPage(), QueryString.Empty, null);
        if (kind == "home")
        {
            var reading = options is null ? null : await options.ReadingAsync(ct);
            if (reading?.FrontPage == FrontPageMode.Page)
            {
                var postsPage = reading.PostsPageId is { } id ? await content.GetAsync(id, ct) : null;
                var archive = postsPage is { IsPublished: true, IsProtected: false } ? router.PermalinkFor(postsPage) : router.ArchiveFor("post");
                if (archive is not null)
                    return (PathString.FromUriComponent(archive), QueryString.Empty, null);
            }
            return (router.FrontPage(), QueryString.Empty, null);
        }
        if (kind == "archive" && router.ArchiveFor("post") is { } archivePath)
            return (PathString.FromUriComponent(archivePath), QueryString.Empty, null);
        if (kind == "type-archive")
        {
            return router.ArchiveFor(template.Name["archive-".Length..]) is { } typeArchive
                ? (PathString.FromUriComponent(typeArchive), QueryString.Empty, null) : null;
        }
        if (kind == "post-format" && PostFormatTerm(template.Name) is { } format)
        {
            if (terms is null || await terms.FindAsync(PostFormats.Taxonomy, format, ct) is null ||
                router.TermArchiveFor(PostFormats.Taxonomy, format) is not { } url)
            {
                return null;
            }
            return SampleRoute(url);
        }
        if (template.CustomTaxonomy is { } taxonomy && terms is not null)
        {
            var term = await TaxonomySampleAsync(template, taxonomy, terms, ct);
            return term is not null && router.TermArchiveFor(taxonomy, term.Slug) is { } url ? SampleRoute(url) : null;
        }
        if (kind == "404")
            return ("/.np-template-preview-missing", QueryString.Empty, null);

        if (kind is "category" or "tag" && terms is not null)
        {
            var prefix = "taxonomy-" + kind;
            var slug = template.Name.Length > prefix.Length ? template.Name[(prefix.Length + 1)..] :
                (await terms.QueryAsync(new TermQuery { Taxonomy = kind, PageSize = 1 }, ct)).Items is [var first, ..] ? first.Slug : null;
            return slug is not null && router.TermArchiveFor(kind, slug) is { } url
                ? (PathString.FromUriComponent(url), QueryString.Empty, null) : null;
        }

        if (template.SingleType is { } type && template.SingleTarget is { } target)
        {
            var sample = await content.FindAsync(type, target, ct);
            if (sample is null && type == "page" && template.Name.StartsWith("page-", StringComparison.Ordinal) &&
                long.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                sample = await content.GetAsync(id, ct);
            }
            return sample is { IsPublished: true, IsProtected: false } && sample.Type == type &&
                router.PermalinkFor(sample) is { } url ? SampleRoute(url, sample) : null;
        }

        var examples = await content.QueryAsync(new ContentQuery
        {
            Types = [kind is "search" or "archive" or "author" or "date" ? "post" : kind],
            Statuses = [ContentStatus.Published],
            PageSize = 20,
        }, ct);
        var candidates = examples.Items.Where(static item => !item.IsProtected).OrderByDescending(item => item.Template == template.Name);
        if (kind is "archive" or "date")
        {
            return candidates.FirstOrDefault()?.PublishedAt is { } published
                ? (PathString.FromUriComponent(router.DateArchiveFor(new DateArchive(published.Year))), QueryString.Empty, null)
                : null;
        }
        if (kind == "author" && users is not null)
        {
            var slug = template.Name.StartsWith("author-", StringComparison.Ordinal) ? template.Name["author-".Length..] :
                candidates.FirstOrDefault()?.AuthorId is { } id ? (await users.GetAsync(id, ct))?.Slug : null;
            return slug is null ? null : (PathString.FromUriComponent(router.AuthorArchiveFor(slug)), QueryString.Empty, null);
        }
        if (kind == "search")
        {
            var title = candidates.FirstOrDefault()?.Title;
            var term = title?.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            return ("/search", term is null ? QueryString.Empty : QueryString.Create("q", term), null);
        }
        foreach (var sample in candidates)
        {
            if (router.PermalinkFor(sample) is { } url)
                return SampleRoute(url, sample);
        }
        return null;
    }

    private async Task<(PathString Path, QueryString Query, Content? Content)?> AssignedSampleAsync(string template, string type, CancellationToken ct)
    {
        var query = ContentQuery.For(type) with { Template = template, Statuses = [ContentStatus.Published], PageSize = 20 };
        while (true)
        {
            var page = await content.QueryAsync(query, ct);
            foreach (var sample in page.Items)
            {
                if (!sample.IsProtected && router.PermalinkFor(sample) is { } url)
                    return SampleRoute(url, sample);
            }
            if ((long)query.Page * query.PageSize >= page.Total || page.Items.Count == 0)
                return null;
            query = query with { Page = query.Page + 1 };
        }
    }

    private static (PathString Path, QueryString Query, Content? Content) SampleRoute(string url, Content? sample = null)
    {
        var separator = url.IndexOf('?', StringComparison.Ordinal);
        return separator < 0 ? (PathString.FromUriComponent(url), QueryString.Empty, sample)
            : (PathString.FromUriComponent(url[..separator]), QueryString.FromUriComponent(url[separator..]), sample);
    }

    private static async Task<Term?> TaxonomySampleAsync(WorkspaceTemplate template, string taxonomy, ITermStore terms, CancellationToken ct)
    {
        if (template.TermTarget is { } target)
        {
            var term = await terms.FindAsync(taxonomy, target, ct);
            if (term is not null)
                return term;
            return long.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
                await terms.GetAsync(id, ct) is { } byId && byId.Taxonomy == taxonomy ? byId : null;
        }

        var query = new TermQuery { Taxonomy = taxonomy, Order = TermOrder.CountDescending, PageSize = 20 };
        Term? fallback = null;
        while (true)
        {
            var page = await terms.QueryAsync(query, ct);
            fallback ??= page.Items is [var first, ..] ? first : null;
            foreach (var term in page.Items)
            {
                if (template.TaxonomyTemplates is not { } names ||
                    !names.Contains(template.Name + "-" + term.Slug) &&
                    !names.Contains(template.Name + "-" + term.Id.ToString(CultureInfo.InvariantCulture)))
                {
                    return term;
                }
            }
            if (page.Page >= page.TotalPages || page.Items.Count == 0)
                return fallback;
            query = query with { Page = query.Page + 1 };
        }
    }

    private static bool IsPageTemplate(ThemeFile file) =>
        file.Path.StartsWith(Prefix, StringComparison.Ordinal) && !file.Path.AsSpan(Prefix.Length).Contains('/') &&
        (file.Path.EndsWith(".liquid", StringComparison.Ordinal) || file.Path.EndsWith(".json", StringComparison.Ordinal));

    private WorkspaceTemplate Describe(ThemeFile file, ThemeManifest manifest)
    {
        var name = Path.GetFileNameWithoutExtension(file.Path);
        var declared = manifest.Templates?.Custom.FirstOrDefault(template => template.Name == name);
        var typeArchive = name.StartsWith("archive-", StringComparison.Ordinal)
            && types.Find(name["archive-".Length..]) is { IsPublic: true, Archive: not null } type && type.Name != "post" ? type : null;
        var (singleType, target) = declared is null ? SingleScope(name) : (null, null);
        var (taxonomy, termTarget) = declared is null ? TaxonomyScope(name) : (null, null);
        var format = PostFormatTerm(name);
        var (label, kind) = name switch
        {
            "home" => (I18n.Mark("TemplateWorkspace.BlogHome"), "home"),
            "front-page" => (I18n.Mark("ThemeDesign.Home"), "index"),
            "index" => (I18n.Mark("TemplateWorkspace.Index"), "index"),
            "archive" or "archive-post" => (I18n.Mark("TemplateWorkspace.Archives"), "archive"),
            "search" => (I18n.Mark("TemplateWorkspace.SearchResults"), "search"),
            "404" => (I18n.Mark("TemplateWorkspace.NotFound"), "404"),
            "single" or "single-post" => (I18n.Mark("TemplateWorkspace.SinglePosts"), "post"),
            "single-page" => (I18n.Mark("Linkoptions.Pages"), "page"),
            "page" => (I18n.Mark("TemplateWorkspace.PageFallback"), "page"),
            "date" => (I18n.Mark("TemplateWorkbench.DateArchives"), "date"),
            "author" => (I18n.Mark("TemplateWorkbench.AuthorArchives"), "author"),
            "taxonomy-category" => (I18n.Mark("TemplateWorkbench.CategoryArchives"), "category"),
            "taxonomy-tag" => (I18n.Mark("TemplateWorkbench.TagArchives"), "tag"),
            _ when name.StartsWith("author-", StringComparison.Ordinal) => (null, "author"),
            _ when name.StartsWith("taxonomy-category-", StringComparison.Ordinal) => (null, "category"),
            _ when name.StartsWith("taxonomy-tag-", StringComparison.Ordinal) => (null, "tag"),
            _ when typeArchive is not null => (null, "type-archive"),
            _ when format is not null => (null, "post-format"),
            _ when taxonomy is not null => (null, "custom-taxonomy"),
            _ when singleType is not null => (null, singleType.Name),
            _ => (null, declared is null ? null : declared.For.FirstOrDefault(static type => type == "page") ?? (declared.For.Count > 0 ? declared.For[0] : "page")),
        };
        var title = declared?.Title is { Length: > 0 } custom
            ? themeTranslations?.Find(manifest.Id, custom) ?? translator[custom].Value
            : typeArchive is not null ? TemplateDraftService.ArchiveTitle(typeArchive, translator, localizers)
            : format is not null ? translator["TemplateWorkspace.FormatArchive", PostFormats.Label(PostFormats.FromSlug(format), translator)].Value
            : taxonomy is not null && termTarget is null ? TemplateDraftService.TaxonomyTitle(taxonomy, localizers)
            : label is null && target is null && singleType is not null ? TemplateDraftService.SingleTitle(singleType, translator, localizers)
            : label is null ? name : translator[label].Value;
        var description = name switch
        {
            "index" => I18n.Mark("TemplateWorkspace.DescribeIndex"),
            "front-page" => I18n.Mark("TemplateWorkspace.DescribeFrontPage"),
            "home" => I18n.Mark("TemplateWorkspace.DescribeBlogHome"),
            "archive" or "archive-post" => I18n.Mark("TemplateWorkspace.DescribeArchives"),
            "search" => I18n.Mark("TemplateWorkspace.DescribeSearch"),
            "404" => I18n.Mark("TemplateWorkspace.DescribeNotFound"),
            "single" or "single-post" => I18n.Mark("TemplateWorkspace.DescribeSinglePost"),
            "single-page" or "page" => I18n.Mark("TemplateWorkspace.DescribePage"),
            "date" => I18n.Mark("TemplateWorkspace.DescribeDate"),
            _ when kind == "author" => I18n.Mark("TemplateWorkspace.DescribeAuthor"),
            _ when kind == "category" => I18n.Mark("TemplateWorkspace.DescribeCategory"),
            _ when kind == "tag" => I18n.Mark("TemplateWorkspace.DescribeTag"),
            _ => null,
        };
        return new WorkspaceTemplate(file, name, title, kind, description is null ? null : translator[description].Value)
        {
            SingleType = singleType?.Name,
            SingleTarget = target,
            CustomTaxonomy = taxonomy?.Name,
            TermTarget = termTarget,
            StockDirectoryExamples = manifest.Id == "twentytwentyfive" &&
                name is "archive" or "search" or "page" or "single" or "home" or "404" or "index" or "page-no-title",
        };
    }

    private (TaxonomyDefinition? Taxonomy, string? Term) TaxonomyScope(string name)
    {
        const string prefix = "taxonomy-";
        if (!name.StartsWith(prefix, StringComparison.Ordinal))
            return (null, null);
        var key = name[prefix.Length..];
        var taxonomy = taxonomies.All.Where(item => item.IsPublic && item.Archive is not null &&
            item.Name is not ("category" or "tag" or PostFormats.Taxonomy) &&
            (key == item.Name || key.StartsWith(item.Name + "-", StringComparison.Ordinal))).MaxBy(static item => item.Name.Length);
        return taxonomy is null ? (null, null) : (taxonomy, key.Length > taxonomy.Name.Length ? key[(taxonomy.Name.Length + 1)..] : null);
    }

    private (ContentTypeDefinition? Type, string? Target) SingleScope(string name)
    {
        if (name.StartsWith("page-", StringComparison.Ordinal) && types.Find("page") is { IsPublic: true } page)
            return (page, name["page-".Length..]);
        const string prefix = "single-";
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || name == "single-page")
            return (null, null);
        var key = name[prefix.Length..];
        var type = types.All.Where(item => item.IsPublic &&
            (key == item.Name || key.StartsWith(item.Name + "-", StringComparison.Ordinal))).MaxBy(static item => item.Name.Length);
        return type is null ? (null, null) : (type, key.Length > type.Name.Length ? key[(type.Name.Length + 1)..] : null);
    }

    private static string? PostFormatTerm(string name)
    {
        const string sitePrefix = "taxonomy-post-format-";
        const string wordpressPrefix = "taxonomy-post_format-";
        var slug = name.StartsWith(sitePrefix, StringComparison.Ordinal) ? name[sitePrefix.Length..]
            : name.StartsWith(wordpressPrefix, StringComparison.Ordinal) ? name[wordpressPrefix.Length..] : null;
        return PostFormats.FromSlug(slug) != PostFormats.Standard ? slug : null;
    }
}
