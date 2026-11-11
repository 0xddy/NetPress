using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Localization;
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

internal sealed record TemplateDraftKind(string Key, string Name, string LabelKey, string Starter, string? Taxonomy = null);
internal sealed record TemplateDraftTarget(long Id, string Label);

internal sealed class TemplateDraftService(IThemeFileCatalog files, ITermStore terms, IUserDirectory users, IStringLocalizer translator, IVisualTemplateStore? visuals = null)
{
    internal const int MaximumCustomTitleLength = 120;
    internal static IReadOnlyList<TemplateDraftKind> Kinds { get; } =
    [
        new("front", "front-page", I18n.Mark("TemplateWorkbench.FrontPage"), "home"),
        new("author", "author", I18n.Mark("TemplateWorkbench.AuthorArchives"), "archive"),
        new("category", "taxonomy-category", I18n.Mark("TemplateWorkbench.CategoryArchives"), "archive", "category"),
        new("date", "date", I18n.Mark("TemplateWorkbench.DateArchives"), "archive"),
        new("tag", "taxonomy-tag", I18n.Mark("TemplateWorkbench.TagArchives"), "archive", "tag"),
        new("custom", "custom", I18n.Mark("TemplateWorkbench.CustomTemplate"), "single-page"),
    ];

    internal bool Available => visuals is not null;

    internal async Task<IReadOnlyList<TemplateDraftTarget>> TargetsAsync(TemplateDraftKind kind, string? search, CancellationToken ct)
    {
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

    internal async Task<VisualTemplateSnapshot?> SeedAsync(string theme, TemplateDraftRequest request, CancellationToken ct)
    {
        if (visuals is null || Kinds.FirstOrDefault(kind => kind.Key == request.Kind) is not { } kind)
            return null;
        var name = kind.Name;
        var title = translator[kind.LabelKey].Value;
        if (kind.Key == "custom")
        {
            if (request.Title?.Trim() is not { Length: > 0 and <= MaximumCustomTitleLength } custom || !Slug(custom, out var slug))
                return null;
            name += "-" + slug;
            title = custom;
        }
        else if (request.Target is { } id)
        {
            var target = kind.Key == "author" && await users.GetAsync(id, ct) is { } author ? (Slug: author.Slug, Label: author.DisplayName) :
                kind.Taxonomy is { } taxonomy && await terms.GetAsync(id, ct) is { } term && term.Taxonomy == taxonomy ? (Slug: term.Slug, Label: term.Name) : default;
            if (target.Slug is not { Length: > 0 and <= 190 } key || key.Contains("..", StringComparison.Ordinal) || !Slugs.IsValid(key))
                return null;
            name += "-" + key;
            title += " — " + target.Label;
        }

        var prefix = "templates/" + name;
        if ((await files.ListAsync(theme, ct)).Any(file => file.Path == prefix + ".json" || file.Path == prefix + ".liquid"))
            return null;

        var starter = request.Starter ? await visuals.OpenAsync("templates/" + kind.Starter + ".liquid", ct) : null;
        var document = (starter?.Document ?? new VisualTemplateDocument(new BlockTree()) { Frame = theme == "twentytwentyfive" ? theme : null }) with
        {
            Title = title.Length > 200 ? title[..200] : title,
            Description = null,
            AuthorId = null,
            ContentTypes = kind.Key == "custom" ? ["post", "page"] : [],
        };
        return new(prefix + ".json", document, null);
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
