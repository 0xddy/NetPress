using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Localization;
using NetPress.Routing;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Services;

internal sealed record TemplateDraftRequest(string Kind, string? Title, long? Target, bool Starter)
{
    internal static TemplateDraftRequest? Read(IQueryCollection query)
    {
        var kind = query["draftKind"].ToString();
        return kind.Length == 0 ? null : new(kind, query["draftTitle"].ToString(),
            long.TryParse(query["draftTarget"], NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null,
            query["draftStarter"] == "1");
    }

    internal QueryString Query() => QueryString.Create("draftKind", Kind)
        .Add("draftTitle", Title ?? "")
        .Add("draftTarget", Target?.ToString(CultureInfo.InvariantCulture) ?? "")
        .Add("draftStarter", Starter ? "1" : "0");
}

internal sealed record TemplateDraftKind(string Key, string Name, string LabelKey, string Starter, string? Taxonomy = null, string? Title = null)
{
    internal string? ContentType { get; init; }
    internal bool CustomTaxonomy { get; init; }
    internal bool GeneralAvailable { get; init; } = true;
    internal bool HasTargets { get; init; } = true;
    internal bool Scoped => (Key == "author" || Taxonomy is not null || ContentType is not null) && HasTargets;
    internal bool LiveSearch => ContentType is not null || CustomTaxonomy;
}
internal sealed record TemplateDraftTarget(long Id, string Label, string? Permalink = null);

internal sealed class TemplateDraftService(IThemeFileCatalog files, ITermStore terms, IUserDirectory users, IStringLocalizer translator,
    IContentTypeRegistry types, ITaxonomyRegistry taxonomies, IStringLocalizerFactory localizers, IContentStore content, IPermalinkRouter router,
    IVisualTemplateStore? visuals = null)
{
    internal const int MaximumCustomTitleLength = 120;
    private static IReadOnlyList<TemplateDraftKind> StandardKinds { get; } =
    [
        new("front", "front-page", I18n.Mark("TemplateWorkbench.FrontPage"), "home"),
        new("author", "author", I18n.Mark("TemplateWorkbench.AuthorArchives"), "archive"),
        new("category", "taxonomy-category", I18n.Mark("TemplateWorkbench.CategoryArchives"), "archive", "category"),
        new("date", "date", I18n.Mark("TemplateWorkbench.DateArchives"), "archive"),
        new("tag", "taxonomy-tag", I18n.Mark("TemplateWorkbench.TagArchives"), "archive", "tag"),
        new("custom", "custom", I18n.Mark("TemplateWorkbench.CustomTemplate"), "single-page"),
    ];

    internal bool Available => visuals is not null;

    internal async Task<IReadOnlyList<TemplateDraftKind>> KindsAsync(string theme, CancellationToken ct)
    {
        var existing = await ExistingAsync(theme, ct);
        var archives = types.All.Where(CanCreateArchive)
            .Select(ArchiveKind)
            .Where(kind => !existing.Contains(kind.Name))
            .OrderBy(static kind => kind.Title, StringComparer.CurrentCultureIgnoreCase);
        var singles = new List<TemplateDraftKind>();
        foreach (var type in types.All.Where(CanCreateSingle))
        {
            var kind = SingleKind(type);
            var available = GeneralAvailable(kind, existing);
            var hasTargets = (await ContentTargetsAsync(kind, null, existing, 1, ct)).Count > 0;
            if (available || hasTargets)
                singles.Add(kind with { GeneralAvailable = available, HasTargets = hasTargets });
        }
        var termArchives = new List<TemplateDraftKind>();
        foreach (var taxonomy in taxonomies.All.Where(CanCreateTaxonomy))
        {
            var kind = TaxonomyKind(taxonomy);
            var available = GeneralAvailable(kind, existing);
            var hasTargets = (await TaxonomyTargetsAsync(kind, null, existing, 1, ct)).Count > 0;
            if (available || hasTargets)
                termArchives.Add(kind with { GeneralAvailable = available, HasTargets = hasTargets });
        }
        return [.. StandardKinds.Take(StandardKinds.Count - 1), .. archives, .. singles,
            .. termArchives.OrderBy(static kind => kind.Title, StringComparer.CurrentCultureIgnoreCase), StandardKinds[^1]];
    }

    private static bool CanCreateTaxonomy(TaxonomyDefinition taxonomy) =>
        taxonomy.IsPublic && taxonomy.Archive is not null && taxonomy.Name is not ("category" or "tag" or PostFormats.Taxonomy);

    private static bool CanCreateSingle(ContentTypeDefinition type) => type.IsPublic && type.Permalink is not null && type.Name != "attachment";

    private static bool CanCreateArchive(ContentTypeDefinition type) => type.IsPublic && type.Archive is not null && type.Name != "attachment";

    private TemplateDraftKind ArchiveKind(ContentTypeDefinition type)
    {
        var name = "archive-" + type.Name;
        return new(name, name, "", "archive", Title: ArchiveTitle(type, translator, localizers));
    }

    private TemplateDraftKind SingleKind(ContentTypeDefinition type)
    {
        var key = "single-" + type.Name;
        var name = type.Name == "page" ? "page" : key;
        var title = type.Name == "page" ? translator["Linkoptions.Pages"].Value : SingleTitle(type, translator, localizers);
        return new(key, name, "", type.Name == "page" ? "single-page" : "single", Title: title) { ContentType = type.Name };
    }

    private TemplateDraftKind TaxonomyKind(TaxonomyDefinition taxonomy)
    {
        var name = "taxonomy-" + taxonomy.Name;
        return new(name, name, "", "archive", taxonomy.Name, TaxonomyTitle(taxonomy, localizers)) { CustomTaxonomy = true };
    }

    private TemplateDraftKind? FindKind(string key)
    {
        if (key.StartsWith("archive-", StringComparison.Ordinal) && types.Find(key["archive-".Length..]) is { } archive && CanCreateArchive(archive))
            return ArchiveKind(archive);
        if (key.StartsWith("single-", StringComparison.Ordinal) && types.Find(key["single-".Length..]) is { } single && CanCreateSingle(single))
            return SingleKind(single);
        if (key.StartsWith("taxonomy-", StringComparison.Ordinal) && taxonomies.Find(key["taxonomy-".Length..]) is { } taxonomy && CanCreateTaxonomy(taxonomy))
            return TaxonomyKind(taxonomy);
        return StandardKinds.FirstOrDefault(kind => kind.Key == key);
    }

    internal static string ArchiveTitle(ContentTypeDefinition type, IStringLocalizer translator, IStringLocalizerFactory localizers)
        => translator["TemplateWorkspace.TypeArchive", ItemLabel(type, localizers)].Value;

    internal static string SingleTitle(ContentTypeDefinition type, IStringLocalizer translator, IStringLocalizerFactory localizers)
        => translator["TemplateWorkspace.SingleItem", ItemLabel(type, localizers)].Value;

    internal static string TaxonomyTitle(TaxonomyDefinition taxonomy, IStringLocalizerFactory localizers) =>
        localizers.Create(taxonomy.PluginId, string.Empty)[string.IsNullOrEmpty(taxonomy.ItemLabel) ? taxonomy.Label : taxonomy.ItemLabel].Value;

    private static string ItemLabel(ContentTypeDefinition type, IStringLocalizerFactory localizers)
    {
        return localizers.Create(type.PluginId, string.Empty)[string.IsNullOrEmpty(type.ItemLabel) ? type.Label : type.ItemLabel].Value;
    }

    internal async Task<IReadOnlyList<TemplateDraftTarget>> TargetsAsync(string theme, TemplateDraftKind kind, string? search, CancellationToken ct)
    {
        if (kind.ContentType is not null)
            return await ContentTargetsAsync(kind, search, await ExistingAsync(theme, ct), string.IsNullOrEmpty(search) ? 10 : 20, ct);
        if (kind.CustomTaxonomy)
            return await TaxonomyTargetsAsync(kind, search, await ExistingAsync(theme, ct), string.IsNullOrEmpty(search) ? 10 : 20, ct);
        if (kind.Key == "author")
        {
            var result = await users.QueryAsync(new UserQuery { PublicNameSearch = search, PageSize = 200 }, ct);
            return [.. result.Items.Select(static user => new TemplateDraftTarget(user.Id, user.DisplayName))];
        }
        if (kind.Taxonomy is not { } taxonomy)
            return [];
        var found = await terms.QueryAsync(new TermQuery { Taxonomy = taxonomy, Search = search, PageSize = 200 }, ct);
        return [.. found.Items.Select(static term => new TemplateDraftTarget(term.Id, term.Name))];
    }

    private async Task<HashSet<string>> ExistingAsync(string theme, CancellationToken ct) =>
        (await files.ListAsync(theme, ct)).Where(static file => file.Path.StartsWith("templates/", StringComparison.Ordinal) &&
            !file.Path.AsSpan("templates/".Length).Contains('/') && Path.GetExtension(file.Path) is ".liquid" or ".json")
            .Select(static file => Path.GetFileNameWithoutExtension(file.Path)).ToHashSet(StringComparer.Ordinal);

    private static bool GeneralAvailable(TemplateDraftKind kind, HashSet<string> existing) =>
        !existing.Contains(kind.Name) && (kind.ContentType != "page" || !existing.Contains("single-page"));

    private static bool CanTarget(TemplateDraftKind kind, Content item, HashSet<string> existing) =>
        item.Type == kind.ContentType && item.IsPublished && TargetPathAvailable(kind, item.Slug, existing) &&
        (item.Type != "page" || !existing.Contains("single-page-" + item.Slug) &&
            !existing.Contains("page-" + item.Id.ToString(CultureInfo.InvariantCulture)));

    private static bool TargetPathAvailable(TemplateDraftKind kind, string slug, HashSet<string> existing) =>
        Slugs.IsValid(slug) && !slug.Contains("..", StringComparison.Ordinal) &&
        kind.Name.Length + slug.Length + "templates/-.json".Length <= 240 &&
        !existing.Contains(kind.Name + "-" + slug);

    private static bool CanTarget(TemplateDraftKind kind, Term term, HashSet<string> existing) =>
        term.Taxonomy == kind.Taxonomy && TargetPathAvailable(kind, term.Slug, existing) &&
        !existing.Contains(kind.Name + "-" + term.Id.ToString(CultureInfo.InvariantCulture));

    private async Task<IReadOnlyList<TemplateDraftTarget>> TaxonomyTargetsAsync(TemplateDraftKind kind, string? search,
        HashSet<string> existing, int limit, CancellationToken ct)
    {
        var query = new TermQuery
        {
            Taxonomy = kind.Taxonomy,
            Search = search,
            Order = string.IsNullOrEmpty(search) ? TermOrder.Count : TermOrder.Name,
            PageSize = 20,
        };
        var targets = new List<TemplateDraftTarget>();
        while (true)
        {
            var page = await terms.QueryAsync(query, ct);
            foreach (var term in page.Items)
            {
                if (CanTarget(kind, term, existing) && router.TermArchiveFor(term.Taxonomy, term.Slug) is { } url)
                {
                    targets.Add(new(term.Id, term.Name, url));
                    if (targets.Count == limit)
                        return targets;
                }
            }
            if (page.Page >= page.TotalPages || page.Items.Count == 0)
                return targets;
            query = query with { Page = query.Page + 1 };
        }
    }

    private async Task<IReadOnlyList<TemplateDraftTarget>> ContentTargetsAsync(TemplateDraftKind kind, string? search,
        HashSet<string> existing, int limit, CancellationToken ct)
    {
        var query = ContentQuery.For(kind.ContentType!) with
        {
            Statuses = [ContentStatus.Published],
            Search = search,
            Order = string.IsNullOrEmpty(search) ? ContentOrder.UpdatedAscending : ContentOrder.TitleAscending,
            PageSize = 20,
        };
        var targets = new List<TemplateDraftTarget>();
        while (true)
        {
            var page = await content.QueryAsync(query, ct);
            foreach (var item in page.Items)
            {
                if (CanTarget(kind, item, existing) && router.PermalinkFor(item) is { } url)
                {
                    targets.Add(new(item.Id, item.Title, url));
                    if (targets.Count == limit)
                        return targets;
                }
            }
            if (!page.HasNext || page.Items.Count == 0)
                return targets;
            query = query with { Page = query.Page + 1 };
        }
    }

    internal async Task<VisualTemplateSnapshot?> SeedAsync(string theme, TemplateDraftRequest request, CancellationToken ct)
    {
        if (visuals is null || FindKind(request.Kind) is not { } kind)
            return null;
        var existing = await ExistingAsync(theme, ct);
        var name = kind.Name;
        var title = kind.Title ?? translator[kind.LabelKey].Value;
        if (kind.Key == "custom")
        {
            if (request.Title?.Trim() is not { Length: > 0 and <= MaximumCustomTitleLength } custom || !Slug(custom, out var slug))
                return null;
            name += "-" + slug;
            title = custom;
        }
        else if (kind.ContentType is not null)
        {
            if (request.Target is { } contentId)
            {
                if (await content.GetAsync(contentId, ct) is not { } item || !CanTarget(kind, item, existing))
                    return null;
                name += "-" + item.Slug;
                title = translator["TemplateWorkspace.SingleItem", item.Title].Value;
            }
            else if (!GeneralAvailable(kind, existing))
            {
                return null;
            }
        }
        else if (request.Target is { } id)
        {
            var target = kind.Key == "author" && await users.GetAsync(id, ct) is { } author ? (Slug: author.Slug, Label: author.DisplayName) :
                kind.Taxonomy is { } taxonomy && await terms.GetAsync(id, ct) is { } term && taxonomy == term.Taxonomy && (!kind.CustomTaxonomy || CanTarget(kind, term, existing))
                    ? (Slug: term.Slug, Label: term.Name) : default;
            if (target.Slug is not { Length: > 0 } key || !TargetPathAvailable(kind, key, existing))
                return null;
            name += "-" + key;
            title += " — " + target.Label;
        }

        if (existing.Contains(name))
            return null;
        var prefix = "templates/" + name;

        var starter = request.Starter ? await StarterAsync(kind, request.Target, ct) : null;
        var document = (starter?.Document ?? new VisualTemplateDocument(new BlockTree()) { Frame = theme == "twentytwentyfive" ? theme : null }) with
        {
            Title = title.Length > 200 ? title[..200] : title,
            Description = null,
            AuthorId = null,
            ContentTypes = kind.Key == "custom" ? ["post", "page"] : [],
        };
        return new(prefix + ".json", document, null);
    }

    private async Task<VisualTemplateSnapshot?> StarterAsync(TemplateDraftKind kind, long? target, CancellationToken ct)
    {
        if (kind.CustomTaxonomy)
        {
            if (target is not null && await visuals!.OpenAsync("templates/" + kind.Name + ".liquid", ct) is { } general)
                return general;
            if (await visuals!.OpenAsync("templates/taxonomy.liquid", ct) is { } taxonomy)
                return taxonomy;
        }
        return await visuals!.OpenAsync("templates/" + kind.Starter + ".liquid", ct);
    }

    /// <summary>从内容编辑器立即发布一个可复用模板，内容分配留给当前草稿保存。</summary>
    internal async Task<TemplateSaveResult?> CreateFromContentAsync(string theme, string title, CancellationToken ct)
    {
        if (visuals is null)
            return null;
        var name = "custom-" + (Slug(title, out var slug) ? slug : "template");
        var reserved = (await files.ListAsync(theme, ct)).Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        var constrained = new { type = "constrained" };
        var document = new VisualTemplateDocument(new BlockTree
        {
            Blocks =
            [
                new Block
                {
                    Id = "template-header", Type = "core/group",
                    Attrs = JsonSerializer.SerializeToElement(new { tagName = "header", layout = constrained }),
                    Children = [new Block { Id = "template-site-title", Type = "core/site-title" }, new Block { Id = "template-tagline", Type = "core/site-tagline" }],
                },
                new Block { Id = "template-separator", Type = "core/separator" },
                new Block
                {
                    Id = "template-main", Type = "core/group",
                    Attrs = JsonSerializer.SerializeToElement(new { tagName = "main", anchor = "main" }),
                    Children =
                    [
                        new Block
                        {
                            Id = "template-title-group", Type = "core/group",
                            Attrs = JsonSerializer.SerializeToElement(new { layout = constrained }),
                            Children = [new Block { Id = "template-title", Type = "core/post-title" }],
                        },
                        new Block { Id = "template-content", Type = "core/post-content", Attrs = JsonSerializer.SerializeToElement(new { layout = constrained }) },
                    ],
                },
            ],
        })
        {
            Frame = theme == "twentytwentyfive" ? theme : null,
            Title = title,
            ContentTypes = ["post", "page"],
        };
        for (var suffix = 1; ; suffix++)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = suffix == 1 ? name : name + "-" + suffix.ToString(CultureInfo.InvariantCulture);
            var path = "templates/" + candidate;
            if (reserved.Contains(path + ".json") || reserved.Contains(path + ".liquid"))
                continue;
            // 空版本只允许创建。同名并发请求获胜时，继续尝试下一个后缀。
            if (await visuals.SaveAsync(path + ".json", document, null, ct) is { } result)
                return result;
        }
    }

    private static bool Slug(string title, out string slug)
    {
        slug = string.Join('-', title.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(static piece => string.Concat(piece.Where(static c => char.IsLetterOrDigit(c) || c == '-')))
            .Where(static piece => piece.Length > 0)).Trim('-');
        return slug.Length > 0;
    }
}
