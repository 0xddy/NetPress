using System.Collections.Concurrent;
using Microsoft.Extensions.FileProviders;
using NetPress.Hooks;
using NetPress.Rendering;
using NetPress.Routing;

namespace NetPress.Theming.Liquid;

/// <summary>
/// 模板层级（16「模板层级」）：按请求上下文生成候选名，经 <c>Template.Candidates</c> 过滤，在层叠文件提供者里找第一个存在的，
/// 再经 <c>Template.Selected</c>。结果按候选列表缓存。
/// </summary>
public sealed class TemplateResolver(IFileProvider files)
{
    private readonly ConcurrentDictionary<string, string?> _cache = new(StringComparer.Ordinal);

    /// <summary>按请求生成候选名（不含 <c>templates/</c> 与 <c>.liquid</c>）。</summary>
    /// <param name="request">请求上下文。</param>
    /// <returns>候选名，优先的在前。</returns>
    public static IReadOnlyList<string> Candidates(IRequestContext request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Is404)
        {
            return ["404", "index"];
        }

        if (request.Content is { } content)
        {
            var candidates = new List<string>(9);
            if (request.Route.StaticFrontPage)
            {
                candidates.Add("front-page");   // 「阅读」设置选的静态首页：同 WordPress 先找 front-page
            }

            if (!string.IsNullOrEmpty(content.Template))
            {
                candidates.Add(content.Template);
            }

            if (request.IsAttachment && request.Attachment is { } attachment)
            {
                // 附件页照 WordPress：{类型}-{子类型} → {类型} → attachment，再落到媒体类型的单页模板
                var slash = attachment.MimeType.IndexOf('/', StringComparison.Ordinal);
                var mimeType = slash > 0 ? attachment.MimeType[..slash] : attachment.MimeType;
                if (slash > 0 && slash < attachment.MimeType.Length - 1)
                {
                    candidates.Add($"attachment-{mimeType}-{attachment.MimeType[(slash + 1)..]}");
                }

                candidates.Add($"attachment-{mimeType}");
                candidates.Add("attachment");
            }

            candidates.Add($"single-{content.Type}-{content.Slug}");
            candidates.Add($"single-{content.Type}");
            candidates.Add("single");
            candidates.Add("index");
            return candidates;
        }

        return request.Route.Kind switch
        {
            RouteKind.FrontPage => ["front-page", "home", "index"],
            RouteKind.Archive when request.Route.PostsPage => ["home", "archive-post", "archive", "index"],   // 「阅读」设置选的文章页
            RouteKind.Archive when request.Route.Type is { } type => [$"archive-{type}", "archive", "index"],
            RouteKind.Archive => ["archive", "index"],
            RouteKind.TermArchive when request.Term is { } term => [$"taxonomy-{term.Taxonomy}-{term.Slug}", $"taxonomy-{term.Taxonomy}", "taxonomy", "archive", "index"],
            RouteKind.AuthorArchive when request.Author is { } author => [$"author-{author.Slug}", "author", "archive", "index"],
            RouteKind.DateArchive => ["date", "archive", "index"],
            RouteKind.Search => ["search", "index"],
            RouteKind.Custom when request.Route.Template is { } template => [template, "page", "index"],
            _ => ["index"],
        };
    }

    /// <summary>解析出模板路径。</summary>
    /// <param name="request">请求上下文。</param>
    /// <param name="hooks">钩子。</param>
    /// <returns>模板路径，如 <c>templates/single-post.liquid</c>。</returns>
    /// <exception cref="FileNotFoundException">没有任何候选存在（核心兜底 index 缺失）。</exception>
    public string Resolve(IRequestContext request, IHooks hooks)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        var candidates = hooks.Apply(TemplateHooks.Candidates, Candidates(request), request);
        var selected = Resolve(candidates) ?? throw new FileNotFoundException($"没有任何候选模板存在（{string.Join(" → ", candidates)}），核心兜底 index.liquid 缺失");
        return hooks.Apply(TemplateHooks.Selected, selected, new TemplateSelectedArgs(request, candidates));
    }

    /// <summary>在候选列表里找第一个存在的模板。</summary>
    /// <param name="candidates">候选名。</param>
    /// <returns>模板路径；都不存在为 <see langword="null"/>。</returns>
    public string? Resolve(IReadOnlyList<string> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var key = string.Join('|', candidates);
        return _cache.GetOrAdd(key, static (_, state) =>
        {
            foreach (var name in state.candidates)
            {
                var path = $"templates/{name}.liquid";
                if (state.files.GetFileInfo(path).Exists)
                {
                    return path;
                }
            }

            return null;
        }, (candidates, files));
    }

    /// <summary>清空缓存。</summary>
    public void Invalidate() => _cache.Clear();
}
