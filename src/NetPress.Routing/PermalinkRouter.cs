using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Media;
using NetPress.Sites;

namespace NetPress.Routing;

/// <summary>
/// 由内容类型与分类法注册表生成路由表的固定链接路由器，每个 Shell 一份。<c>/</c> 是首页，<c>/search?q=</c> 与 <c>/?s=</c> 是搜索。
/// <c>/{年}</c> / <c>/{年}/{月}</c> / <c>/{年}/{月}/{日}</c> 日期归档（全是数字、年四位，排在类型归档之前——同 WordPress 的重写规则顺序）；
/// <c>/{归档段}</c> 类型归档；<c>/{分类法归档前缀}/{术语 slug}</c> 术语归档；<c>/author/{slug}</c> 作者归档；<c>/attachment/{slug}</c> 附件页（媒体类型登记了才有）；
/// 按模式匹配单页（字面段多的模式优先，共用同一模式的类型一起作为候选）；任何列表都接受 <c>/page/{n}</c> 后缀。
/// 固定链接设置（<see cref="PermalinkSettings"/>，同 WordPress「设置 → 固定链接」）改写两处：文章（<c>post</c>）的链接结构——WordPress 的结构标签，
/// 空串是「朴素」<c>/?p=123</c>——与分类目录 / 标签归档的前缀。设置每次从 <see cref="PermalinkSettingsProvider"/> 取，改了不用重建 Shell。
/// </summary>
public sealed partial class PermalinkRouter : ISlugPermalinkRouter, IBatchPermalinkRouter
{
    private const string SearchSegment = "search";
    private const string PageSegment = "page";
    private const string AuthorSegment = "author";
    private const string AttachmentSegment = "attachment";
    private const string SlugToken = "{slug}";

    private readonly List<ContentTypeDefinition> _publicTypes;
    private readonly Dictionary<string, string> _archives;
    private readonly List<TaxonomyDefinition> _publicTaxonomies;
    private readonly Dictionary<string, TaxonomyDefinition> _taxonomies;
    private readonly Dictionary<string, ContentTypeDefinition> _types;
    private readonly IReadOnlyList<string> _frontTypes;
    private readonly PermalinkSettingsProvider? _settings;
    private readonly ISiteInfo? _site;
    private readonly IServiceScopeFactory? _scopes;
    private readonly TimeProvider _time;
    private readonly bool _searchEnabled;
    private Tables? _tables;

    /// <summary>由注册表构建（不读固定链接设置：各类型用自己声明的固定链接）。</summary>
    /// <param name="types">冻结后的内容类型注册表。</param>
    /// <param name="taxonomies">冻结后的分类法注册表。</param>
    public PermalinkRouter(IContentTypeRegistry types, ITaxonomyRegistry taxonomies)
        : this(types, taxonomies, null, null, null, null, true)
    {
    }

    /// <summary>由注册表与固定链接设置构建。</summary>
    /// <param name="types">冻结后的内容类型注册表。</param>
    /// <param name="taxonomies">冻结后的分类法注册表。</param>
    /// <param name="settings">固定链接设置；<see langword="null"/> 为不读。</param>
    /// <param name="site">站点信息（日期标签按站点时区）；<see langword="null"/> 按 UTC。</param>
    /// <param name="scopes">作用域工厂（<c>%category%</c> / <c>%author%</c> 要查术语与作者的 slug）；<see langword="null"/> 时这两个标签用占位。</param>
    /// <param name="time">时间源（新建内容的链接样例用「现在」）；<see langword="null"/> 为系统时间。</param>
    public PermalinkRouter(IContentTypeRegistry types, ITaxonomyRegistry taxonomies, PermalinkSettingsProvider? settings, ISiteInfo? site, IServiceScopeFactory? scopes, TimeProvider? time)
        : this(types, taxonomies, settings, site, scopes, time, true)
    {
    }

    internal PermalinkRouter(IContentTypeRegistry types, ITaxonomyRegistry taxonomies, PermalinkSettingsProvider? settings, ISiteInfo? site, IServiceScopeFactory? scopes, TimeProvider? time, bool searchEnabled)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(taxonomies);
        _publicTypes = [.. types.All.Where(static t => t.IsPublic && t.Permalink is not null)];
        _archives = new Dictionary<string, string>(StringComparer.Ordinal);
        var front = new List<string>();
        foreach (var type in _publicTypes)
        {
            if (type.Archive is { } archive)
            {
                _archives[archive] = type.Name;
            }

            if (type.ShowOnFrontPage)
            {
                front.Add(type.Name);
            }
        }

        _publicTaxonomies = [.. taxonomies.All.Where(static t => t.IsPublic && t.Archive is not null)];
        _taxonomies = taxonomies.All.ToDictionary(static t => t.Name, StringComparer.Ordinal);
        _types = types.All.ToDictionary(static t => t.Name, StringComparer.Ordinal);
        _frontTypes = front;
        _settings = settings;
        _site = site;
        _scopes = scopes;
        _time = time ?? TimeProvider.System;
        _searchEnabled = searchEnabled;
    }

    /// <inheritdoc />
    public RouteValues Match(PathString path, IQueryCollection? query = null)
    {
        var tables = Current();
        var raw = path.Value ?? "/";
        var segments = Split(raw);
        var pathPage = PathPage(segments);
        if (pathPage is not null)
        {
            segments = segments[..^2];
        }

        var page = pathPage ?? 1;
        var contentPage = QueryPage(query, "page") ?? page;
        if (segments.Length == 0)
        {
            if (_types.ContainsKey(MediaContentType.Name) &&
                long.TryParse(query?["attachment_id"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var attachmentId) && attachmentId > 0)
            {
                return new RouteValues { Kind = RouteKind.Singular, Path = raw, Types = [MediaContentType.Name], ContentId = attachmentId, Page = contentPage };
            }
            // 「朴素」结构：/?p=123
            if (tables.Plain && long.TryParse(query?["p"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
            {
                return new RouteValues { Kind = RouteKind.Singular, Path = raw, Types = [PermalinkSettings.PostType], ContentId = id, Page = contentPage };
            }
            if (long.TryParse(query?["page_id"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var pageId) && pageId > 0)
            {
                return new RouteValues { Kind = RouteKind.Singular, Path = raw, Types = ["page"], ContentId = pageId, Page = contentPage };
            }
            if (query?.ContainsKey("s") == true)
                return _searchEnabled ? Search(raw, query["s"].ToString(), query, page) : RouteValues.NotFound(raw);

            if (query?["post_format"].ToString() is { Length: > 0 } format
                && tables.TermArchives.FirstOrDefault(static a => a.Taxonomy == PostFormats.Taxonomy) is { } formatArchive)
            {
                if (int.TryParse(query["paged"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var requestedPage) && requestedPage > 0)
                    page = requestedPage;
                return new RouteValues { Kind = RouteKind.TermArchive, Path = raw, Types = formatArchive.Types, Taxonomy = PostFormats.Taxonomy, Term = "post-format-" + format, Page = page };
            }
            if (query is not null && (query.ContainsKey("m") || query.ContainsKey("year")))
                return QueryDate(raw, query, page);
            return new RouteValues { Kind = RouteKind.FrontPage, Path = raw, Types = _frontTypes, Page = QueryPage(query, "paged") ?? page };
        }

        if (_searchEnabled && segments.Length == 1 && segments[0] == SearchSegment)
            return Search(raw, query?["q"].ToString(), query, page);

        if (TryMatchDate(segments, out var date))
        {
            return new RouteValues { Kind = RouteKind.DateArchive, Path = raw, Types = _frontTypes, Page = QueryPage(query, "paged") ?? page, Year = date.Year, Month = date.Month, Day = date.Day };
        }

        if (segments.Length == 1 && _archives.TryGetValue(segments[0], out var archiveType))
        {
            return new RouteValues { Kind = RouteKind.Archive, Path = raw, Types = [archiveType], Page = page };
        }

        foreach (var archive in tables.TermArchives)
        {
            if (segments.Length == archive.Base.Length + 1 && segments[^1].Length > 0 && archive.Base.AsSpan().SequenceEqual(segments.AsSpan(0, archive.Base.Length)))
            {
                var term = archive.Taxonomy == PostFormats.Taxonomy ? "post-format-" + segments[^1] : segments[^1];
                return new RouteValues { Kind = RouteKind.TermArchive, Path = raw, Types = archive.Types, Taxonomy = archive.Taxonomy, Term = term, Page = page };
            }
        }

        if (segments.Length == 2 && segments[0] == AuthorSegment && segments[1].Length > 0)
        {
            return new RouteValues { Kind = RouteKind.AuthorArchive, Path = raw, Types = _frontTypes, Author = segments[1], Page = page };
        }

        // 附件页（WordPress 的 is_attachment）：媒体不是公开类型，没有自己的固定链接模式，这里给它一条固定的
        if (segments.Length == 2 && segments[0] == AttachmentSegment && segments[1].Length > 0 && _types.ContainsKey(MediaContentType.Name))
        {
            return new RouteValues { Kind = RouteKind.Singular, Path = raw, Types = [MediaContentType.Name], Slug = segments[1], Page = contentPage };
        }

        foreach (var pattern in tables.Patterns)
        {
            if (pattern.TryMatch(segments, out var slug, out var contentId))
            {
                return new RouteValues { Kind = RouteKind.Singular, Path = raw, Types = pattern.Types, Slug = slug, ContentId = contentId, Page = contentPage };
            }
        }

        return RouteValues.NotFound(raw);
    }

    /// <inheritdoc />
    public bool CanLinkBySlug(string type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        return _types.TryGetValue(type, out var definition) && definition.IsPublic && definition.Permalink is not null && !Current().Structures.ContainsKey(type);
    }

    /// <inheritdoc />
    public string? PermalinkFor(string type, string slug)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        if (type == MediaContentType.Name)
        {
            return _types.ContainsKey(type) ? "/" + AttachmentSegment + "/" + Uri.EscapeDataString(slug) : null;
        }

        if (!_types.TryGetValue(type, out var definition) || !definition.IsPublic || definition.Permalink is not { } permalink)
        {
            return null;
        }

        // 还没有内容（新建页的固定链接样例）：日期用现在，ID 用 0，分类 / 作者用占位
        return Current().Structures.TryGetValue(type, out var structure)
            ? Expand(structure, slug, 0, _time.GetUtcNow(), (Content?)null, null)
            : permalink.Replace(SlugToken, Uri.EscapeDataString(slug), StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public string? PermalinkFor(Content content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Type == MediaContentType.Name || !Current().Structures.TryGetValue(content.Type, out var structure) || !_types.TryGetValue(content.Type, out var definition) || !definition.IsPublic)
        {
            return PermalinkFor(content.Type, content.Slug);
        }

        return Expand(structure, content.Slug, content.Id, content.PublishedAt ?? content.CreatedAt, content, content.AuthorId);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string?>> PermalinkForBatchAsync(IReadOnlyList<Content> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return [];
        }

        var tables = Current();
        var needsCategory = false;
        var needsAuthor = false;
        foreach (var content in items)
        {
            if (content.Type != MediaContentType.Name && tables.Structures.TryGetValue(content.Type, out var structure)
                && _types.TryGetValue(content.Type, out var definition) && definition.IsPublic)
            {
                needsCategory |= structure.Contains("%category%", StringComparison.Ordinal);
                needsAuthor |= structure.Contains("%author%", StringComparison.Ordinal);
            }
        }

        Dictionary<long, string>? categorySlugs = null;
        string? defaultCategorySlug = null;
        Dictionary<long, string>? authorSlugs = null;
        IHooks? hooks = null;

        if ((needsCategory || needsAuthor) && _scopes is not null)
        {
            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetService<NetPressDbContext>();
            hooks = scope.ServiceProvider.GetService<IHooks>();
            if (db is not null)
            {
                if (needsCategory)
                {
                    var termIds = new HashSet<long>();
                    foreach (var content in items)
                    {
                        if (content.Terms.TryGetValue(PermalinkSettings.CategoryTaxonomy, out var ids))
                        {
                            foreach (var id in ids)
                            {
                                termIds.Add(id);
                            }
                        }
                    }

                    categorySlugs = new Dictionary<long, string>(termIds.Count);
                    foreach (var chunk in termIds.Chunk(500))
                    {
                        var rows = await db.Terms.AsNoTracking()
                            .Where(t => t.Taxonomy == PermalinkSettings.CategoryTaxonomy && chunk.Contains(t.Id))
                            .Select(static t => new { t.Id, t.Slug })
                            .ToListAsync(cancellationToken);
                        foreach (var row in rows)
                        {
                            categorySlugs[row.Id] = row.Slug;
                        }
                    }

                    defaultCategorySlug = await db.Terms.AsNoTracking()
                        .Where(static t => t.Taxonomy == PermalinkSettings.CategoryTaxonomy)
                        .OrderBy(static t => t.Id)
                        .Select(static t => t.Slug)
                        .FirstOrDefaultAsync(cancellationToken);
                }

                if (needsAuthor)
                {
                    var authorIds = items.Where(static c => c.AuthorId.HasValue).Select(static c => c.AuthorId!.Value).Distinct().ToArray();
                    authorSlugs = new Dictionary<long, string>(authorIds.Length);
                    foreach (var chunk in authorIds.Chunk(500))
                    {
                        var rows = await db.UserProfiles.AsNoTracking()
                            .Where(u => chunk.Contains(u.UserId))
                            .Select(static u => new { u.UserId, u.Slug })
                            .ToListAsync(cancellationToken);
                        foreach (var row in rows)
                        {
                            authorSlugs[row.UserId] = row.Slug;
                        }
                    }
                }
            }
        }

        var results = new string?[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var content = items[i];
            if (content.Type == MediaContentType.Name || !tables.Structures.TryGetValue(content.Type, out var structure)
                || !_types.TryGetValue(content.Type, out var definition) || !definition.IsPublic)
            {
                results[i] = PermalinkFor(content.Type, content.Slug);
                continue;
            }

            results[i] = Expand(structure, content.Slug, content.Id, content.PublishedAt ?? content.CreatedAt,
                () => ResolveBatchCategorySlug(content, categorySlugs, defaultCategorySlug, hooks),
                () => content.AuthorId is { } authorId && authorSlugs is not null && authorSlugs.TryGetValue(authorId, out var slug) ? slug : null);
        }

        return results;
    }

    private static string? ResolveBatchCategorySlug(Content content, Dictionary<long, string>? categorySlugs, string? defaultCategorySlug, IHooks? hooks)
    {
        if (categorySlugs is not null && content.Terms.TryGetValue(PermalinkSettings.CategoryTaxonomy, out var ids) && ids.Count > 0)
        {
            var fallback = ids.Min();
            var selected = hooks?.Apply(PermalinkHooks.PrimaryTerm.For(PermalinkSettings.CategoryTaxonomy), fallback, content) ?? fallback;
            if (ids.Contains(selected) && categorySlugs.TryGetValue(selected, out var chosen))
            {
                return chosen;
            }

            long bestId = long.MaxValue;
            string? bestSlug = null;
            foreach (var id in ids)
            {
                if (id < bestId && categorySlugs.TryGetValue(id, out var slug))
                {
                    bestId = id;
                    bestSlug = slug;
                }
            }

            if (bestSlug is not null)
            {
                return bestSlug;
            }
        }

        return defaultCategorySlug;
    }

    /// <inheritdoc />
    public string? ArchiveFor(string type, int page = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        return _types.TryGetValue(type, out var definition) && definition.Archive is { } archive ? WithPage("/" + archive, page) : null;
    }

    /// <inheritdoc />
    public string? TermArchiveFor(string taxonomy, string slug, int page = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        if (!_taxonomies.TryGetValue(taxonomy, out var definition) || !definition.IsPublic || definition.Archive is null)
        {
            return null;
        }

        var tables = Current();
        var archive = tables.TermArchives.FirstOrDefault(a => a.Taxonomy == taxonomy);
        var prefix = archive is null ? "/" + definition.Archive : "/" + string.Join('/', archive.Base);
        if (taxonomy == PostFormats.Taxonomy && slug.StartsWith("post-format-", StringComparison.Ordinal))
        {
            slug = slug["post-format-".Length..];
            if (tables.Plain)
                return "/?post_format=" + Uri.EscapeDataString(slug) + (page > 1 ? "&paged=" + page.ToString(CultureInfo.InvariantCulture) : "");
        }
        return WithPage(prefix + "/" + Uri.EscapeDataString(slug), page);
    }

    /// <summary>某个分类法归档的前缀（站内路径，<c>/</c> 开头，不带结尾斜杠），如 <c>/category</c>；不公开为 <see langword="null"/>。</summary>
    /// <param name="taxonomy">分类法名。</param>
    /// <returns>前缀。</returns>
    public string? TermArchiveBase(string taxonomy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taxonomy);
        return Current().TermArchives.FirstOrDefault(a => a.Taxonomy == taxonomy) is { } archive ? "/" + string.Join('/', archive.Base) : null;
    }

    /// <inheritdoc />
    public string AuthorArchiveFor(string slug, int page = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        return WithPage("/" + AuthorSegment + "/" + Uri.EscapeDataString(slug), page);
    }

    /// <inheritdoc />
    public string DateArchiveFor(DateArchive date, int page = 1)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $"/{date.Year:D4}");
        if (date.Month is { } month)
        {
            path = string.Create(CultureInfo.InvariantCulture, $"{path}/{month:D2}");
        }

        if (date.Day is { } day)
        {
            path = string.Create(CultureInfo.InvariantCulture, $"{path}/{day:D2}");
        }

        return WithPage(path, page);
    }

    /// <inheritdoc />
    public string FrontPage(int page = 1) => page <= 1 ? "/" : WithPage("", page);

    /// <summary>一到三段全是数字、第一段四位的路径是日期归档：<c>/2026</c>、<c>/2026/10</c>、<c>/2026/10/26</c>（月日一到两位；2 月 30 日之类不算）。</summary>
    private static bool TryMatchDate(string[] segments, out DateArchive date)
    {
        date = default;
        if (segments.Length is < 1 or > 3 || segments[0].Length != 4)
        {
            return false;
        }

        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.Length == 0 || (i > 0 && segment.Length > 2) || !segment.All(char.IsAsciiDigit))
            {
                return false;
            }
        }

        var year = int.Parse(segments[0], NumberStyles.None, CultureInfo.InvariantCulture);
        int? month = segments.Length > 1 ? int.Parse(segments[1], NumberStyles.None, CultureInfo.InvariantCulture) : null;
        int? day = segments.Length > 2 ? int.Parse(segments[2], NumberStyles.None, CultureInfo.InvariantCulture) : null;
        if (!DateArchive.IsValid(year, month, day))
        {
            return false;
        }

        date = new DateArchive(year, month, day);
        return true;
    }

    private static string WithPage(string basePath, int page) =>
        page <= 1 ? (basePath.Length == 0 ? "/" : basePath) : string.Create(CultureInfo.InvariantCulture, $"{basePath}/{PageSegment}/{page}");

    private static string[] Split(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static int? PathPage(string[] segments) => segments.Length >= 2 && segments[^2] == PageSegment &&
        int.TryParse(segments[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var page) && page > 0 ? page : null;

    private RouteValues Search(string path, string? term, IQueryCollection? query, int page)
    {
        var requestedType = query?["post_type"].ToString();
        // 搜索包含公开页面，显式筛选也不能查询内部类型。
        var types = _publicTypes.Where(type => string.IsNullOrEmpty(requestedType) || requestedType == "any"
                || string.Equals(type.Name, requestedType, StringComparison.Ordinal))
            .Select(static type => type.Name).ToArray();
        return types.Length == 0 ? RouteValues.NotFound(path) : new RouteValues
        {
            Kind = RouteKind.Search,
            Path = path,
            Types = types,
            Page = QueryPage(query, "paged") ?? page,
            Search = string.IsNullOrWhiteSpace(term) ? null : term.Trim(),
        };
    }

    internal static int? QueryPage(IQueryCollection? query, string name) =>
        int.TryParse(query?[name].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var page) && page > 0 ? page : null;

    internal static int ListingPage(string path, IQueryCollection query) => QueryPage(query, "paged") ?? PathPage(Split(path)) ?? 1;

    /// <summary>当前设置下的路由表（设置换了就重建一份；构建是确定的，并发时多建一次也无妨）。</summary>
    private Tables Current()
    {
        var settings = _settings?.Current ?? PermalinkSettings.Default;
        var tables = Volatile.Read(ref _tables);
        if (tables is null || !ReferenceEquals(tables.Settings, settings))
        {
            tables = Build(settings);
            Volatile.Write(ref _tables, tables);
        }

        return tables;
    }

    private Tables Build(PermalinkSettings settings)
    {
        // 单页模式：文章的结构由设置改写（「朴素」时没有模式，走 /?p=），其余类型用自己声明的；同一形状的模式合在一起作为候选
        var structures = new Dictionary<string, string>(StringComparer.Ordinal);
        var plain = false;
        if (settings.Structure is { } structure && _types.TryGetValue(PermalinkSettings.PostType, out var post) && post.IsPublic && post.Permalink is not null)
        {
            if (structure.Length == 0)
            {
                plain = true;
            }

            structures[PermalinkSettings.PostType] = structure;
        }

        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var templates = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in _publicTypes)
        {
            string template;
            if (structures.TryGetValue(type.Name, out var custom))
            {
                if (custom.Length == 0)
                {
                    continue;
                }

                template = custom;
            }
            else
            {
                template = type.Permalink!;
            }

            var key = Shape(template);
            if (!grouped.TryGetValue(key, out var list))
            {
                list = [];
                grouped[key] = list;
                templates[key] = template;
            }

            list.Add(type.Name);
        }

        var patterns = grouped
            .Select(g => new Pattern(templates[g.Key], g.Value))
            .OrderByDescending(static p => p.Literals)
            .ThenByDescending(static p => p.Constrained)
            .ThenBy(static p => p.Template, StringComparer.Ordinal)
            .ToList();

        // 术语归档前缀：分类目录 / 标签用设置里的（空为缺省），其余用分类法自己声明的；长的前缀先匹配
        var publicTypes = _publicTypes;
        var termArchives = _publicTaxonomies
            .Select(t => new TermArchive(t.Name, Split(BaseFor(t, settings)), [.. publicTypes.Where(t.AppliesTo).Select(static c => c.Name)]))
            .Where(static a => a.Base.Length > 0)
            .OrderByDescending(static a => a.Base.Length)
            .ToList();
        return new Tables(settings, patterns, termArchives, structures, plain);
    }

    private static string BaseFor(TaxonomyDefinition taxonomy, PermalinkSettings settings)
    {
        var custom = taxonomy.Name switch
        {
            PermalinkSettings.CategoryTaxonomy => settings.CategoryBase,
            PermalinkSettings.TagTaxonomy => settings.TagBase,
            _ => null,
        };
        return string.IsNullOrEmpty(custom) ? taxonomy.Archive! : custom;
    }

    /// <summary>模式的「形状」：<c>%postname%</c> 与 <c>{slug}</c> 一样，结尾斜杠不算——形状相同的类型共用一个模式。</summary>
    private static string Shape(string template) =>
        "/" + string.Join('/', Split(template.Replace("%postname%", SlugToken, StringComparison.Ordinal)));

    /// <summary>按结构标签展开一条文章的链接。</summary>
    private string Expand(string structure, string slug, long id, DateTimeOffset at, Content? content, long? authorId) =>
        Expand(structure, slug, id, at, () => CategorySlug(content), () => AuthorSlug(authorId));

    private string Expand(string structure, string slug, long id, DateTimeOffset at, Func<string?> categorySlug, Func<string?> authorSlug)
    {
        if (structure.Length == 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"/?p={id}");
        }

        var local = Local(at);
        var builder = new StringBuilder(structure.Length + slug.Length + 16);
        var position = 0;
        foreach (Match token in TokenPattern().Matches(structure))
        {
            builder.Append(structure, position, token.Index - position);
            builder.Append(token.Value switch
            {
                "%year%" => local.ToString("yyyy", CultureInfo.InvariantCulture),
                "%monthnum%" => local.ToString("MM", CultureInfo.InvariantCulture),
                "%day%" => local.ToString("dd", CultureInfo.InvariantCulture),
                "%hour%" => local.ToString("HH", CultureInfo.InvariantCulture),
                "%minute%" => local.ToString("mm", CultureInfo.InvariantCulture),
                "%second%" => local.ToString("ss", CultureInfo.InvariantCulture),
                "%post_id%" => id.ToString(CultureInfo.InvariantCulture),
                "%postname%" or SlugToken => Uri.EscapeDataString(slug),
                "%category%" => Uri.EscapeDataString(categorySlug() ?? "uncategorized"),
                "%author%" => Uri.EscapeDataString(authorSlug() ?? "author"),
                _ => token.Value,
            });
            position = token.Index + token.Length;
        }

        builder.Append(structure, position, structure.Length - position);
        return builder.ToString();
    }

    private RouteValues QueryDate(string path, IQueryCollection query, int page)
    {
        var encoded = query["m"].ToString();
        int year;
        int? month = null;
        int? day = null;
        if (encoded.Length > 0)
        {
            if (encoded.Length is not (4 or 6 or 8) || encoded.Any(static value => value is < '0' or > '9'))
                return RouteValues.NotFound(path);
            year = int.Parse(encoded.AsSpan(0, 4), CultureInfo.InvariantCulture);
            if (encoded.Length >= 6)
                month = int.Parse(encoded.AsSpan(4, 2), CultureInfo.InvariantCulture);
            if (encoded.Length == 8)
                day = int.Parse(encoded.AsSpan(6, 2), CultureInfo.InvariantCulture);
        }
        else if (!int.TryParse(query["year"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out year))
        {
            return RouteValues.NotFound(path);
        }
        else
        {
            // 原生分项地址中的无效月份回到年归档，无效日期回到对应的月归档。
            var monthText = query["monthnum"].ToString();
            var dayText = query["day"].ToString();
            var monthNumber = 0;
            var dayNumber = 0;
            if ((monthText.Length > 0 && !int.TryParse(monthText, NumberStyles.None, CultureInfo.InvariantCulture, out monthNumber)) ||
                (dayText.Length > 0 && !int.TryParse(dayText, NumberStyles.None, CultureInfo.InvariantCulture, out dayNumber)))
            {
                return RouteValues.NotFound(path);
            }
            if (monthNumber is >= 1 and <= 12)
            {
                month = monthNumber;
                if (DateArchive.IsValid(year, month, dayNumber))
                    day = dayNumber;
            }
        }
        int? week = null;
        if (query.ContainsKey("w"))
        {
            if (!int.TryParse(query["w"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number is < 0 or > 53)
                return RouteValues.NotFound(path);
            week = number;
        }
        if (!DateArchive.IsValid(year, month, day))
            return RouteValues.NotFound(path);
        return new RouteValues { Kind = RouteKind.DateArchive, Path = path, Types = _frontTypes, Page = QueryPage(query, "paged") ?? page, Year = year, Month = month, Day = day, Week = week };
    }

    private DateTime Local(DateTimeOffset at) => SiteTime.LocalClock(at, _site?.Current.TimeZone);

    /// <summary><c>%category%</c> 优先使用扩展选择的已关联分类，否则使用 ID 最小的分类。</summary>
    private string? CategorySlug(Content? content)
    {
        if (_scopes is null)
        {
            return null;
        }

        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetService<NetPressDbContext>();
        if (db is null)
        {
            return null;
        }

        var terms = db.Terms.AsNoTracking().Where(static t => t.Taxonomy == PermalinkSettings.CategoryTaxonomy);
        if (content is not null && content.Terms.TryGetValue(PermalinkSettings.CategoryTaxonomy, out var ids) && ids.Count > 0)
        {
            var fallback = ids.Min();
            var selected = scope.ServiceProvider.GetService<IHooks>()?
                .Apply(PermalinkHooks.PrimaryTerm.For(PermalinkSettings.CategoryTaxonomy), fallback, content) ?? fallback;
            var assigned = terms.Where(t => ids.Contains(t.Id)).OrderByDescending(t => t.Id == selected)
                .ThenBy(static t => t.Id).Select(static t => t.Slug).FirstOrDefault();
            if (assigned is not null)
            {
                return assigned;
            }
        }

        return terms.OrderBy(static t => t.Id).Select(static t => t.Slug).FirstOrDefault();
    }

    /// <summary><c>%author%</c>：作者的 slug。</summary>
    private string? AuthorSlug(long? authorId)
    {
        if (_scopes is null || authorId is not { } id)
        {
            return null;
        }

        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetService<NetPressDbContext>();
        return db?.UserProfiles.AsNoTracking().Where(u => u.UserId == id).Select(static u => u.Slug).FirstOrDefault();
    }

    [GeneratedRegex(@"%(?:year|monthnum|day|hour|minute|second|post_id|postname|category|author)%|\{slug\}", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    private sealed record TermArchive(string Taxonomy, string[] Base, IReadOnlyList<string> Types);

    private sealed record Tables(PermalinkSettings Settings, IReadOnlyList<Pattern> Patterns, IReadOnlyList<TermArchive> TermArchives, IReadOnlyDictionary<string, string> Structures, bool Plain);

    /// <summary>一个单页模式：每段要么是字面，要么是含结构标签的正则；能取出 slug（<c>%postname%</c> / <c>{slug}</c>）或 ID（<c>%post_id%</c>）。</summary>
    private sealed class Pattern
    {
        private readonly Segment[] _segments;

        public Pattern(string template, IReadOnlyList<string> types)
        {
            Template = template;
            Types = types;
            _segments = [.. Split(template).Select(static s => new Segment(s))];
            Literals = _segments.Count(static s => s.Regex is null);
            Constrained = _segments.Count(static s => s.Constrained);
        }

        public string Template { get; }

        public IReadOnlyList<string> Types { get; }

        /// <summary>字面段数（多的先匹配）。</summary>
        public int Literals { get; }

        /// <summary>带数字标签（年月日、ID）的段数（同样字面段数时先匹配）。</summary>
        public int Constrained { get; }

        public bool TryMatch(string[] input, out string? slug, out long? contentId)
        {
            slug = null;
            contentId = null;
            if (input.Length != _segments.Length)
            {
                return false;
            }

            for (var i = 0; i < _segments.Length; i++)
            {
                var segment = _segments[i];
                if (segment.Regex is null)
                {
                    if (!string.Equals(segment.Text, input[i], StringComparison.Ordinal))
                    {
                        return false;
                    }

                    continue;
                }

                var match = segment.Regex.Match(input[i]);
                if (!match.Success)
                {
                    return false;
                }

                if (match.Groups["slug"] is { Success: true } s)
                {
                    slug = s.Value;
                }

                if (match.Groups["id"] is { Success: true } idGroup && long.TryParse(idGroup.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                {
                    contentId = id;
                }
            }

            return slug is not null || contentId is not null;
        }
    }

    /// <summary>模式里的一段。</summary>
    private sealed class Segment
    {
        public Segment(string text)
        {
            Text = text;
            if (!TokenPattern().IsMatch(text))
            {
                return;
            }

            var regex = new StringBuilder("^");
            var position = 0;
            foreach (Match token in TokenPattern().Matches(text))
            {
                regex.Append(System.Text.RegularExpressions.Regex.Escape(text[position..token.Index]));
                regex.Append(token.Value switch
                {
                    "%year%" => @"\d{4}",
                    "%monthnum%" or "%day%" or "%hour%" or "%minute%" or "%second%" => @"\d{1,2}",
                    "%post_id%" => @"(?<id>\d+)",
                    "%postname%" or SlugToken => "(?<slug>.+?)",
                    _ => "[^/]+?",
                });
                Constrained |= token.Value is not ("%postname%" or SlugToken or "%category%" or "%author%");
                position = token.Index + token.Length;
            }

            regex.Append(System.Text.RegularExpressions.Regex.Escape(text[position..])).Append('$');
            Regex = new Regex(regex.ToString(), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        }

        public string Text { get; }

        public Regex? Regex { get; }

        public bool Constrained { get; }
    }
}
