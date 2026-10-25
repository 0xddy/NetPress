using Microsoft.AspNetCore.Http;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Rendering;
using NetPress.Users;

namespace NetPress.Routing;

/// <summary>
/// 前端控制器：路径 → 路由值 → 主查询 → 请求上下文 → 旧 slug 跳转 / 拦截 → 渲染 → 收尾，每一步都有钩子（13「前端控制器」）。
/// 请求作用域，由 Shell 管线的兜底中间件调用。
/// </summary>
public sealed class FrontController
{
    private readonly IPermalinkRouter _router;
    private readonly IContentStore _contents;
    private readonly ITermStore _terms;
    private readonly IUserDirectory _users;
    private readonly RequestContext _request;
    private readonly IPageRenderer _renderer;
    private readonly IHooks _hooks;
    private readonly IContentTypeRegistry _types;

    /// <summary>创建前端控制器。</summary>
    /// <param name="router">固定链接路由器。</param>
    /// <param name="contents">内容存储。</param>
    /// <param name="terms">术语存储。</param>
    /// <param name="users">用户目录。</param>
    /// <param name="request">请求上下文。</param>
    /// <param name="renderer">页面渲染器。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="types">内容类型（猜旧链接时找公开的类型）。</param>
    public FrontController(IPermalinkRouter router, IContentStore contents, ITermStore terms, IUserDirectory users, RequestContext request, IPageRenderer renderer, IHooks hooks, IContentTypeRegistry types)
    {
        ArgumentNullException.ThrowIfNull(types);
        _types = types;
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(hooks);
        _router = router;
        _contents = contents;
        _terms = terms;
        _users = users;
        _request = request;
        _renderer = renderer;
        _hooks = hooks;
    }

    /// <summary>按路径最后一段找唯一一篇已发布的、别名正好相同的公开内容；它的固定链接和请求的不一样就跳过去。</summary>
    private async Task<string?> GuessAsync(RouteValues route, HttpContext http, CancellationToken cancellationToken)
    {
        var slug = route.Slug ?? http.Request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        var types = _types.All.Where(static t => t.IsPublic && t.Permalink is not null).Select(static t => t.Name).ToList();
        if (string.IsNullOrEmpty(slug) || types.Count == 0)
        {
            return null;
        }

        var found = await _contents.QueryAsync(new ContentQuery { Types = types, Statuses = [ContentStatus.Published], Slug = slug, PageSize = 2 }, cancellationToken);
        if (found.Items.Count != 1 || _router.PermalinkFor(found.Items[0]) is not { } permalink)
        {
            return null;
        }

        var requested = (http.Request.Path.Value ?? "/").TrimEnd('/');
        return string.Equals(permalink.TrimEnd('/'), requested, StringComparison.Ordinal) ? null : permalink + http.Request.QueryString.Value;
    }

    /// <summary>处理一个前台请求。</summary>
    /// <param name="http">请求。</param>
    /// <returns>完成任务。</returns>
    public async Task HandleAsync(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        var cancellationToken = http.RequestAborted;

        // 1. 解析
        var route = _hooks.Apply(RequestHooks.Routing, _router.Match(http.Request.Path, http.Request.Query), http);

        // 2. 主查询（术语归档先找术语、作者归档先找作者，找不到就是 404，不查内容）
        var contents = ContentPage.Empty;
        Term? term = null;
        User? author = null;
        if (route.Kind == RouteKind.TermArchive && route.Taxonomy is { } taxonomy && route.Term is { } slug)
        {
            term = await _terms.FindAsync(taxonomy, slug, cancellationToken);
        }
        else if (route.Kind == RouteKind.AuthorArchive && route.Author is { } authorSlug)
        {
            author = await _users.FindBySlugAsync(authorSlug, cancellationToken);
        }

        var resolvable = route.Kind switch
        {
            RouteKind.NotFound => false,
            RouteKind.TermArchive => term is not null,
            RouteKind.AuthorArchive => author is not null,
            _ => true,
        };
        if (resolvable)
        {
            var query = ContentQuery.FromRoute(route);
            if (author is not null)
            {
                query = query with { AuthorId = author.Id };
            }

            query = _hooks.Apply(QueryHooks.Building, query, new QueryBuildArgs(route, IsMain: true));
            contents = await _contents.QueryAsync(query, cancellationToken);
        }

        // 2b. 单页没查到：slug 改过的话 301 到新地址
        string? redirect = null;
        if (route.Kind == RouteKind.Singular && contents.Items.Count == 0 && route.Slug is { } oldSlug)
        {
            var moved = await _contents.FindBySlugHistoryAsync(route.Types, oldSlug, cancellationToken);
            if (moved is { IsPublished: true } && _router.PermalinkFor(moved) is { } permalink)
            {
                redirect = permalink + http.Request.QueryString.Value;
            }
        }

        // 2c. 还是没有：按最后一段当别名猜（WordPress 的 redirect_guess_404_permalink）——改了固定链接结构后旧链接 301 到新地址
        if (redirect is null && contents.Items.Count == 0 && route.Kind is RouteKind.Singular or RouteKind.NotFound)
        {
            redirect = await GuessAsync(route, http, cancellationToken);
        }

        // 3. 请求上下文就绪
        _request.SetMain(route, contents, term, author);
        var resolved = new RequestResolved(_request);
        await _hooks.DoAsync(RequestHooks.Resolved, resolved, cancellationToken);

        // 4. 跳转或拦截
        if (redirect is not null)
        {
            http.Response.Redirect(redirect, permanent: true);
        }
        else
        {
            var intercepted = await _hooks.TakeoverAsync(RequestHooks.Intercept, resolved, cancellationToken);
            if (intercepted.Handled && intercepted.Value is { } result)
            {
                await result.ExecuteAsync(http);
            }
            else
            {
                // 5–6. 选模板并渲染
                await _renderer.RenderAsync(http, _request, cancellationToken);
            }
        }

        // 7. 收尾
        await _hooks.DoAsync(RequestHooks.Completed, new RequestCompleted(_request, http.Response.StatusCode), cancellationToken);
    }
}
