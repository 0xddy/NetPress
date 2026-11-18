using Microsoft.AspNetCore.Http;
using NetPress.Contents;
using NetPress.Hooks;

namespace NetPress.Routing;

/// <summary>请求上下文就绪。</summary>
/// <param name="Request">请求上下文。</param>
public sealed record RequestResolved(IRequestContext Request);

/// <summary>请求处理完毕。</summary>
/// <param name="Request">请求上下文。</param>
/// <param name="StatusCode">响应状态码。</param>
public sealed record RequestCompleted(IRequestContext Request, int StatusCode);

/// <summary>构造查询时的附带信息。</summary>
/// <param name="Route">路由值。</param>
/// <param name="IsMain">是否前端控制器的主查询。</param>
public readonly record struct QueryBuildArgs(RouteValues Route, bool IsMain)
{
    /// <summary>是否搜索。</summary>
    public bool IsSearch => Route.Kind == RouteKind.Search;
}

/// <summary>前端控制器的钩子，顺序见 13「前端控制器」。</summary>
public static class RequestHooks
{
    /// <summary>Shell 完成 HTTP 身份认证后、进入后台、API 或前台管线前触发。匿名请求同样经过；通过响应回调可观察最终状态。</summary>
    public static readonly ActionHook<HttpContext> Authenticated = new("request.authenticated");

    /// <summary>公开前台请求开始、匹配路由之前；返回结果可省去主查询。认证已完成，管理、API、静态文件和预览不经过此入口。</summary>
    public static readonly TakeoverHook<HttpContext, IResult> Starting = new("request.starting");

    /// <summary>路径匹配成路由值之后。参数：请求上下文。相当于 <c>parse_request</c>。</summary>
    public static readonly FilterHook<RouteValues, HttpContext> Routing = new("request.routing");

    /// <summary>决定已通过访问检查的媒体是显示附件页，还是重定向到原文件。</summary>
    public static readonly AsyncFilterHook<bool, ContentRef> AttachmentPages = new("request.attachment-pages");

    /// <summary>请求上下文就绪（主查询已执行）。相当于 <c>wp</c> / <c>template_redirect</c> 之前。</summary>
    public static readonly ActionHook<RequestResolved> Resolved = new("request.resolved");

    /// <summary>拦截：返回结果（跳转、Feed、站点地图、登录要求）就不再渲染模板。相当于 <c>template_redirect</c>。</summary>
    public static readonly TakeoverHook<RequestResolved, IResult> Intercept = new("request.intercept");

    /// <summary>公开请求的响应写完之后；内部重新分派只收尾一次。提前接管时 <c>Request.IsResolved</c> 为假。相当于 <c>shutdown</c>。</summary>
    public static readonly ActionHook<RequestCompleted> Completed = new("request.completed");
}

/// <summary>查询钩子。</summary>
public static class QueryHooks
{
    /// <summary>改查询意图。参数里的 <see cref="QueryBuildArgs.IsMain"/> 标明这是主查询。相当于 <c>pre_get_posts</c>。</summary>
    public static readonly FilterHook<ContentQuery, QueryBuildArgs> Building = new("query.building");
}
