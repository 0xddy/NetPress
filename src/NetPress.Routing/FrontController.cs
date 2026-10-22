using Microsoft.AspNetCore.Http;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Rendering;

namespace NetPress.Routing;

/// <summary>
/// 前端控制器：路径 → 路由值 → 主查询 → 请求上下文 → 拦截 → 渲染 → 收尾，每一步都有钩子（13「前端控制器」）。
/// 请求作用域，由 Shell 管线的兜底中间件调用。
/// </summary>
public sealed class FrontController
{
    private readonly IPermalinkRouter _router;
    private readonly IContentStore _contents;
    private readonly RequestContext _request;
    private readonly IPageRenderer _renderer;
    private readonly IHooks _hooks;

    /// <summary>创建前端控制器。</summary>
    /// <param name="router">固定链接路由器。</param>
    /// <param name="contents">内容存储。</param>
    /// <param name="request">请求上下文。</param>
    /// <param name="renderer">页面渲染器。</param>
    /// <param name="hooks">钩子。</param>
    public FrontController(IPermalinkRouter router, IContentStore contents, RequestContext request, IPageRenderer renderer, IHooks hooks)
    {
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(hooks);
        _router = router;
        _contents = contents;
        _request = request;
        _renderer = renderer;
        _hooks = hooks;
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

        // 2. 主查询
        var contents = ContentPage.Empty;
        if (route.Kind != RouteKind.NotFound)
        {
            var query = _hooks.Apply(QueryHooks.Building, ContentQuery.FromRoute(route), new QueryBuildArgs(route, IsMain: true));
            contents = await _contents.QueryAsync(query, cancellationToken);
        }

        // 3. 请求上下文就绪
        _request.SetMain(route, contents);
        var resolved = new RequestResolved(_request);
        await _hooks.DoAsync(RequestHooks.Resolved, resolved, cancellationToken);

        // 4. 拦截
        var intercepted = await _hooks.TakeoverAsync(RequestHooks.Intercept, resolved, cancellationToken);
        if (intercepted.Handled && intercepted.Value is { } result)
        {
            await result.ExecuteAsync(http);
        }
        else
        {
            // 5–6. 选模板并渲染（第 4 周由主题子系统实现）
            await _renderer.RenderAsync(http, _request, cancellationToken);
        }

        // 7. 收尾
        await _hooks.DoAsync(RequestHooks.Completed, new RequestCompleted(_request, http.Response.StatusCode), cancellationToken);
    }
}
