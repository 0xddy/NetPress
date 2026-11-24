using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Rendering;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Routing;

/// <summary>
/// 草稿预览（<see cref="ContentPreview.Prefix"/> + 内容 ID）：登录且能编辑这条内容的人，按前台模板看任何状态的内容
/// （草稿、待审、定时、私有都行，回收站 404）。<c>?autosave=1</c> 把最近一条自动保存覆盖到内容上再渲染。
/// 预览独立于固定链接的读取授权。普通地址读取已保存内容，自动保存只在显式预览中使用。请求作用域。
/// </summary>
internal sealed class ContentPreviewHandler
{
    private readonly IContentStore _contents;
    private readonly IContentAuthorizer _authorizer;
    private readonly IPermalinkRouter _router;
    private readonly RequestContext _request;
    private readonly IPageRenderer _renderer;
    private readonly IBlockSanitizer? _sanitizer;

    /// <summary>创建预览处理器。</summary>
    /// <param name="contents">内容存储。</param>
    /// <param name="authorizer">内容授权。</param>
    /// <param name="router">固定链接路由器。</param>
    /// <param name="request">请求上下文。</param>
    /// <param name="renderer">页面渲染器。</param>
    /// <param name="sanitizer">可选区块清洗器。</param>
    public ContentPreviewHandler(IContentStore contents, IContentAuthorizer authorizer, IPermalinkRouter router, RequestContext request, IPageRenderer renderer, IBlockSanitizer? sanitizer = null)
    {
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(authorizer);
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(renderer);
        _contents = contents;
        _authorizer = authorizer;
        _router = router;
        _request = request;
        _renderer = renderer;
        _sanitizer = sanitizer;
    }

    /// <summary>路径是不是预览地址。</summary>
    /// <param name="path">请求路径。</param>
    /// <param name="id">内容 ID。</param>
    /// <returns>是预览地址则为 <see langword="true"/>。</returns>
    public static bool TryMatch(PathString path, out long id)
    {
        id = 0;
        var value = path.Value;
        return value is not null
            && value.StartsWith(ContentPreview.Prefix, StringComparison.Ordinal)
            && long.TryParse(value[ContentPreview.Prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out id);
    }

    /// <summary>处理一个预览请求。</summary>
    /// <param name="http">请求。</param>
    /// <param name="id">内容 ID。</param>
    /// <returns>完成任务。</returns>
    public async Task HandleAsync(HttpContext http, long id)
    {
        ArgumentNullException.ThrowIfNull(http);
        var cancellationToken = http.RequestAborted;

        // 预览页不进缓存、不进搜索引擎
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["X-Robots-Tag"] = "noindex";

        if (http.User.Identity?.IsAuthenticated != true && !http.User.IsSystem())
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var content = await _contents.GetAsync(id, cancellationToken);
        if (content is null || content.Status == ContentStatus.Trashed)
        {
            await NotFoundAsync(http, cancellationToken);
            return;
        }

        if (!await _authorizer.CanAsync(http.User, ContentOperation.Edit, content, cancellationToken))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (IsOn(http.Request.Query["autosave"]) && await AutosaveAsync(http, content.Id, cancellationToken) is { } autosave)
        {
            var viewerId = http.User.GetUserId();
            var previewBody = _sanitizer is not null && autosave.AuthorId != viewerId
                ? _sanitizer.Sanitize(autosave.Body, new SanitizeContext(false) { DropUnsafeUrls = true })
                : autosave.Body;
            content = content with { Title = autosave.Title, Excerpt = autosave.Excerpt, Body = previewBody, Fields = autosave.Fields };
        }

        var staticFrontPage = false;
        if (content.Type == "page" && IsOn(http.Request.Query["editorCanvas"]))
        {
            var contentOnly = IsOn(http.Request.Query["contentOnly"]);
            http.Features.Set<IContentEditorCanvasFeature>(new EditorCanvas(content.Id, contentOnly));
            if (content.IsProtected)
                content = content with { Password = null };
            if (http.RequestServices.GetService<ISiteOptions>() is { } options)
            {
                var reading = await options.ReadingAsync(cancellationToken);
                staticFrontPage = reading.FrontPage == FrontPageMode.Page && reading.FrontPageId == content.Id;
            }
        }

        // 构造与固定链接命中时相同的上下文：单页、当前内容就是这一条（类型不公开时路径退回预览地址）
        var route = new RouteValues
        {
            Kind = RouteKind.Singular,
            Path = staticFrontPage ? _router.FrontPage() : _router.PermalinkFor(content) ?? http.Request.Path.Value ?? ContentPreview.Path(id),
            Types = [content.Type],
            Slug = content.Slug,
            StaticFrontPage = staticFrontPage,
        };
        _request.SetMain(route, new ContentPage([content], 1, 1, 1));
        await _renderer.RenderAsync(http, _request, cancellationToken);
    }

    /// <summary>最近一条自动保存：优先自己的（存储层按草稿作者每篇一条），没有就取最新的一条。</summary>
    private async Task<Revision?> AutosaveAsync(HttpContext http, long contentId, CancellationToken cancellationToken)
    {
        var revisions = await _contents.RevisionsAsync(contentId, includeAutosaves: true, cancellationToken);
        var autosaves = revisions.Where(static r => r.Kind == RevisionKind.Autosave).ToList();
        var mine = http.User.GetUserId() is { } userId ? autosaves.Find(r => r.AuthorId == userId) : null;
        return mine ?? (autosaves.Count > 0 ? autosaves[0] : null);
    }

    /// <summary>按前台的 404 渲染（主题的 404 模板），响应码 404。</summary>
    private Task NotFoundAsync(HttpContext http, CancellationToken cancellationToken)
    {
        _request.SetMain(RouteValues.NotFound(http.Request.Path.Value ?? ContentPreview.Prefix), ContentPage.Empty);
        return _renderer.RenderAsync(http, _request, cancellationToken);
    }

    private static bool IsOn(string? value) =>
        value is "1" or "on" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private sealed record EditorCanvas(long ContentId, bool ContentOnly) : IContentEditorCanvasFeature;
}
