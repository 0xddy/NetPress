using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.FileProviders;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Media;
using NetPress.Rendering;
using NetPress.Routing;

namespace NetPress.Theming.Liquid;

/// <summary>
/// 模板层级（16「模板层级」）：按请求上下文生成候选名，经 <c>Template.Candidates</c> 过滤，在层叠文件提供者里找第一个存在的，
/// 再经 <c>Template.Selected</c>。结果按候选列表缓存。
/// </summary>
public sealed class TemplateResolver(IFileProvider files)
{
    private ConcurrentDictionary<(string Candidates, bool PreferTheme), string?> _cache = new();

    internal bool CacheTemplates { get; init; } = true;
    internal bool UseTwentyTwentyFiveHierarchy { get; init; }
    internal IReadOnlySet<string> AssignedPageTemplates { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    internal static IReadOnlyList<string> FrontPageCandidates { get; } =
        Array.AsReadOnly<string>(["front-page", "home", "index"]);

    private static IReadOnlyList<string> DefaultPostsPageCandidates { get; } =
        Array.AsReadOnly<string>(["home", "archive-post", "archive", "index"]);

    private static IReadOnlyList<string> TwentyTwentyFivePostsPageCandidates { get; } =
        Array.AsReadOnly<string>(["home", "index"]);

    private static IReadOnlyList<string> PostsPageCandidates(bool useTwentyTwentyFiveHierarchy) =>
        useTwentyTwentyFiveHierarchy ? TwentyTwentyFivePostsPageCandidates : DefaultPostsPageCandidates;

    /// <summary>按请求生成候选名（不含 <c>templates/</c> 与模板扩展名）。</summary>
    /// <param name="request">请求上下文。</param>
    /// <returns>候选名，优先的在前。</returns>
    public static IReadOnlyList<string> Candidates(IRequestContext request) =>
        Candidates(request, false, false);

    private static IReadOnlyList<string> Candidates(IRequestContext request, bool privacyPolicy,
        bool useTwentyTwentyFiveHierarchy, IReadOnlySet<string>? assignedPageTemplates = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Is404)
        {
            return ["404", "index"];
        }

        if (request.Content is { } content)
        {
            return ContentCandidates(content, request.Route.StaticFrontPage, request.IsAttachment ? request.Attachment : null,
                privacyPolicy, useTwentyTwentyFiveHierarchy, assignedPageTemplates);
        }

        return request.Route.Kind switch
        {
            RouteKind.FrontPage => FrontPageCandidates,
            RouteKind.Archive when request.Route.PostsPage => PostsPageCandidates(useTwentyTwentyFiveHierarchy),
            RouteKind.Archive when request.Route.Type is { } type => [$"archive-{type}", "archive", "index"],
            RouteKind.Archive => ["archive", "index"],
            RouteKind.TermArchive when request.Term is { Taxonomy: PostFormats.Taxonomy } format =>
                [$"taxonomy-{PostFormats.Taxonomy}-{format.Slug}", $"taxonomy-post_format-{format.Slug}", $"taxonomy-{PostFormats.Taxonomy}", "taxonomy-post_format", "taxonomy", "archive", "index"],
            RouteKind.TermArchive when request.Term is { Taxonomy: not ("category" or "tag") } custom =>
                TaxonomyCandidates(custom),
            RouteKind.TermArchive when request.Term is { } term => [$"taxonomy-{term.Taxonomy}-{term.Slug}", $"taxonomy-{term.Taxonomy}", "taxonomy", "archive", "index"],
            RouteKind.AuthorArchive when request.Author is { } author => [$"author-{author.Slug}", "author", "archive", "index"],
            RouteKind.DateArchive => ["date", "archive", "index"],
            RouteKind.Search => ["search", "index"],
            RouteKind.Custom when request.Route.Template is { } template => [template, "page", "index"],
            _ => ["index"],
        };
    }

    private static IReadOnlyList<string> TaxonomyCandidates(Term term)
    {
        var prefix = "taxonomy-" + term.Taxonomy;
        var id = term.Id.ToString(CultureInfo.InvariantCulture);
        return term.Slug == id ? [prefix + "-" + term.Slug, prefix, "taxonomy", "archive", "index"]
            : [prefix + "-" + term.Slug, prefix + "-" + id, prefix, "taxonomy", "archive", "index"];
    }

    private static List<string> ContentCandidates(Content content, bool staticFrontPage, MediaItem? attachment, bool privacyPolicy,
        bool useTwentyTwentyFiveHierarchy, IReadOnlySet<string>? assignedPageTemplates)
    {
        var candidates = new List<string>(9);
        if (staticFrontPage)
            candidates.Add("front-page");
        if (privacyPolicy)
            candidates.Add("privacy-policy");
        if (!string.IsNullOrEmpty(content.Template))
            candidates.Add(content.Template);
        if (attachment is not null)
        {
            // 附件页先匹配 MIME 类型，再匹配媒体单页。
            var slash = attachment.MimeType.IndexOf('/', StringComparison.Ordinal);
            var mimeType = slash > 0 ? attachment.MimeType[..slash] : attachment.MimeType;
            if (slash > 0 && slash < attachment.MimeType.Length - 1)
                candidates.Add($"attachment-{mimeType}-{attachment.MimeType[(slash + 1)..]}");
            candidates.Add($"attachment-{mimeType}");
            candidates.Add("attachment");
        }
        candidates.Add($"single-{content.Type}-{content.Slug}");
        if (content.Type == "page")
        {
            var bySlug = $"page-{content.Slug}";
            var byId = "page-" + content.Id.ToString(CultureInfo.InvariantCulture);
            if (assignedPageTemplates?.Contains(bySlug) != true)
                candidates.Add(bySlug);
            if (byId != bySlug && assignedPageTemplates?.Contains(byId) != true)
                candidates.Add(byId);
        }
        candidates.Add($"single-{content.Type}");
        if (content.Type == "page")
            candidates.Add("page");
        // 二〇二五页面的通用兜底是 singular，文章单篇模板只用于文章等单篇内容。
        if (content.Type != "page" || !useTwentyTwentyFiveHierarchy)
            candidates.Add("single");
        candidates.Add("singular");
        candidates.Add("index");
        return candidates;
    }

    /// <summary>解析出模板路径。</summary>
    /// <param name="request">请求上下文。</param>
    /// <param name="hooks">钩子。</param>
    /// <returns>模板路径，如 <c>templates/single-post.liquid</c>。</returns>
    /// <exception cref="FileNotFoundException">没有任何候选存在（核心兜底 index 缺失）。</exception>
    public string Resolve(IRequestContext request, IHooks hooks) => Resolve(request, hooks, false);

    internal string? ResolvePostsPage() => Resolve(PostsPageCandidates(UseTwentyTwentyFiveHierarchy));

    internal string? ResolveContent(Content content, bool staticFrontPage, bool privacyPolicy) =>
        Resolve(ContentCandidates(content, staticFrontPage, null, privacyPolicy, UseTwentyTwentyFiveHierarchy, AssignedPageTemplates));

    internal string Resolve(IRequestContext request, IHooks hooks, bool privacyPolicy)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        var candidates = hooks.Apply(TemplateHooks.Candidates,
            Candidates(request, privacyPolicy, UseTwentyTwentyFiveHierarchy, AssignedPageTemplates), request);
        // 具名端点先匹配自己的模板（含核心实现），然后才回退到主题的通用设计。
        var preferTheme = UseTwentyTwentyFiveHierarchy && request.Route.Kind != RouteKind.Custom;
        var selected = Resolve(candidates, preferTheme) ?? throw new FileNotFoundException($"没有任何候选模板存在（{string.Join(" → ", candidates)}），核心兜底 index.liquid 缺失");
        return hooks.Apply(TemplateHooks.Selected, selected, new TemplateSelectedArgs(request, candidates));
    }

    /// <summary>在候选列表里找第一个存在的模板。</summary>
    /// <param name="candidates">候选名。</param>
    /// <returns>模板路径；都不存在为 <see langword="null"/>。</returns>
    public string? Resolve(IReadOnlyList<string> candidates) => Resolve(candidates, UseTwentyTwentyFiveHierarchy);

    private string? Resolve(IReadOnlyList<string> candidates, bool preferTheme)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var key = (string.Join('|', candidates), preferTheme);
        if (!CacheTemplates)
        {
            return LookupCandidate(key, (candidates, files));
        }

        return Volatile.Read(ref _cache).GetOrAdd(key, LookupCandidate, (candidates, files));
    }

    private static string? LookupCandidate((string Candidates, bool PreferTheme) lookup, (IReadOnlyList<string> candidates, IFileProvider files) state)
    {
        string? coreFallback = null;
        foreach (var name in state.candidates)
        {
            var liquid = $"templates/{name}.liquid";
            var blocks = $"templates/{name}.json";
            // 先比较候选，再比较来源层，避免父主题 JSON 遮住子主题的同名 Liquid。
            if (state.files is LayeredFileProvider layered)
            {
                var jsonLayer = layered.LayerOf(blocks);
                var liquidLayer = layered.LayerOf(liquid);
                var useBlocks = jsonLayer >= 0 && (liquidLayer < 0 || jsonLayer <= liquidLayer);
                var layer = useBlocks ? jsonLayer : liquidLayer;
                if (layer < 0)
                    continue;
                var path = useBlocks ? blocks : liquid;
                if (!lookup.PreferTheme || layer < layered.LayerCount - 1)
                    return path;
                coreFallback ??= path;
            }
            else
            {
                if (state.files.GetFileInfo(blocks).Exists)
                    return blocks;
                if (state.files.GetFileInfo(liquid).Exists)
                    return liquid;
            }
        }

        return coreFallback;
    }

    /// <summary>替换缓存快照，失效前开始的选路计算不进入新缓存。</summary>
    public void Invalidate() => Volatile.Write(ref _cache, new());
}
