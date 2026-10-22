using System.Globalization;
using Microsoft.AspNetCore.Http;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;

namespace NetPress.Routing;

/// <summary>
/// 由内容类型与分类法注册表生成路由表的固定链接路由器，每个 Shell 一份。规则：<c>/</c> 首页；<c>/search?q=</c> 搜索；
/// <c>/{归档段}</c> 类型归档；<c>/{分类法归档段}/{术语 slug}</c> 术语归档；<c>/author/{slug}</c> 作者归档；按模式匹配单页（字面段多的模式优先，共用同一模式的类型一起作为候选）；
/// 任何列表都接受 <c>/page/{n}</c> 后缀。
/// </summary>
public sealed class PermalinkRouter : IPermalinkRouter
{
    private const string SearchSegment = "search";
    private const string PageSegment = "page";
    private const string AuthorSegment = "author";

    private readonly IReadOnlyList<Pattern> _patterns;
    private readonly Dictionary<string, string> _archives;
    private readonly Dictionary<string, TermArchive> _termArchives;
    private readonly Dictionary<string, TaxonomyDefinition> _taxonomies;
    private readonly Dictionary<string, ContentTypeDefinition> _types;
    private readonly IReadOnlyList<string> _frontTypes;

    /// <summary>由注册表构建。</summary>
    /// <param name="types">冻结后的内容类型注册表。</param>
    /// <param name="taxonomies">冻结后的分类法注册表。</param>
    public PermalinkRouter(IContentTypeRegistry types, ITaxonomyRegistry taxonomies)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(taxonomies);
        var patterns = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var archives = new Dictionary<string, string>(StringComparer.Ordinal);
        var front = new List<string>();
        var publicTypes = types.All.Where(static t => t.IsPublic && t.Permalink is not null).ToList();
        foreach (var type in publicTypes)
        {
            var permalink = type.Permalink!;
            if (!patterns.TryGetValue(permalink, out var list))
            {
                list = [];
                patterns[permalink] = list;
            }

            list.Add(type.Name);
            if (type.Archive is { } archive)
            {
                archives[archive] = type.Name;
            }

            if (type.ShowOnFrontPage)
            {
                front.Add(type.Name);
            }
        }

        var termArchives = new Dictionary<string, TermArchive>(StringComparer.Ordinal);
        foreach (var taxonomy in taxonomies.All.Where(static t => t.IsPublic && t.Archive is not null))
        {
            termArchives[taxonomy.Archive!] = new TermArchive(taxonomy.Name, [.. publicTypes.Where(taxonomy.AppliesTo).Select(static t => t.Name)]);
        }

        _patterns = [.. patterns.Select(static p => new Pattern(p.Key, Split(p.Key), p.Value)).OrderByDescending(static p => p.Segments.Count(static s => s != "{slug}")).ThenBy(static p => p.Template, StringComparer.Ordinal)];
        _archives = archives;
        _termArchives = termArchives;
        _taxonomies = taxonomies.All.ToDictionary(static t => t.Name, StringComparer.Ordinal);
        _types = types.All.ToDictionary(static t => t.Name, StringComparer.Ordinal);
        _frontTypes = front;
    }

    /// <inheritdoc />
    public RouteValues Match(PathString path, IQueryCollection? query = null)
    {
        var raw = path.Value ?? "/";
        var segments = Split(raw);
        var page = 1;
        if (segments.Length >= 2 && segments[^2] == PageSegment && int.TryParse(segments[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1)
        {
            page = n;
            segments = segments[..^2];
        }

        if (segments.Length == 0)
        {
            return new RouteValues { Kind = RouteKind.FrontPage, Path = raw, Types = _frontTypes, Page = page };
        }

        if (segments.Length == 1 && segments[0] == SearchSegment)
        {
            var term = query?["q"].ToString();
            return new RouteValues { Kind = RouteKind.Search, Path = raw, Types = _frontTypes, Page = page, Search = string.IsNullOrWhiteSpace(term) ? null : term.Trim() };
        }

        if (segments.Length == 1 && _archives.TryGetValue(segments[0], out var archiveType))
        {
            return new RouteValues { Kind = RouteKind.Archive, Path = raw, Types = [archiveType], Page = page };
        }

        if (segments.Length == 2 && segments[1].Length > 0 && _termArchives.TryGetValue(segments[0], out var termArchive))
        {
            return new RouteValues { Kind = RouteKind.TermArchive, Path = raw, Types = termArchive.Types, Taxonomy = termArchive.Taxonomy, Term = segments[1], Page = page };
        }

        if (segments.Length == 2 && segments[0] == AuthorSegment && segments[1].Length > 0)
        {
            return new RouteValues { Kind = RouteKind.AuthorArchive, Path = raw, Types = _frontTypes, Author = segments[1], Page = page };
        }

        foreach (var pattern in _patterns)
        {
            if (pattern.TryMatch(segments, out var slug))
            {
                return new RouteValues { Kind = RouteKind.Singular, Path = raw, Types = pattern.Types, Slug = slug, Page = page };
            }
        }

        return RouteValues.NotFound(raw);
    }

    /// <inheritdoc />
    public string? PermalinkFor(string type, string slug)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        return _types.TryGetValue(type, out var definition) && definition.IsPublic && definition.Permalink is { } permalink
            ? permalink.Replace("{slug}", Uri.EscapeDataString(slug), StringComparison.Ordinal)
            : null;
    }

    /// <inheritdoc />
    public string? PermalinkFor(Content content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return PermalinkFor(content.Type, content.Slug);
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
        return _taxonomies.TryGetValue(taxonomy, out var definition) && definition.IsPublic && definition.Archive is { } archive
            ? WithPage("/" + archive + "/" + Uri.EscapeDataString(slug), page)
            : null;
    }

    /// <inheritdoc />
    public string AuthorArchiveFor(string slug, int page = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        return WithPage("/" + AuthorSegment + "/" + Uri.EscapeDataString(slug), page);
    }

    /// <inheritdoc />
    public string FrontPage(int page = 1) => page <= 1 ? "/" : WithPage("", page);

    private static string WithPage(string basePath, int page) =>
        page <= 1 ? (basePath.Length == 0 ? "/" : basePath) : string.Create(CultureInfo.InvariantCulture, $"{basePath}/{PageSegment}/{page}");

    private static string[] Split(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private sealed record TermArchive(string Taxonomy, IReadOnlyList<string> Types);

    private sealed class Pattern(string template, string[] segments, IReadOnlyList<string> types)
    {
        public string Template { get; } = template;

        public string[] Segments { get; } = segments;

        public IReadOnlyList<string> Types { get; } = types;

        public bool TryMatch(string[] input, out string slug)
        {
            slug = "";
            if (input.Length != Segments.Length)
            {
                return false;
            }

            for (var i = 0; i < Segments.Length; i++)
            {
                if (Segments[i] == "{slug}")
                {
                    if (input[i].Length == 0 || input[i] == SearchSegment)
                    {
                        return false;
                    }

                    slug = input[i];
                }
                else if (!string.Equals(Segments[i], input[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return slug.Length > 0;
        }
    }
}
