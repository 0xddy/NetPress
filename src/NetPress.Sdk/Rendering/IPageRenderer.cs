using Microsoft.AspNetCore.Http;
using NetPress.Routing;

namespace NetPress.Rendering;

/// <summary>自定义端点页面渲染选项：显式控制状态码、是否允许共享公开页面缓存及其依赖标签。</summary>
public sealed record PageRenderOptions
{
    /// <summary>响应状态码，默认 <see cref="StatusCodes.Status200OK"/>。</summary>
    public int StatusCode { get; init; } = StatusCodes.Status200OK;

    /// <summary>
    /// 当前自定义页面是否为可共享给所有匿名访客的公开文档（默认 <see langword="false"/>）。
    /// 仅当页面通过前台公开管线（如 <c>RequestHooks.Starting</c>）渲染、同一 URL 与 Turbo 分区唯一决定响应正文、
    /// 完全不含用户私密态、不依赖未声明 Cookie 或查询参数、且允许输出缓存与入口极速缓存（如 TurboCache）复用时才设为 <see langword="true"/>；
    /// 若在 API/管理端点中调用，页面缓存会自动安全降级为不缓存。
    /// </summary>
    public bool Cacheable { get; init; }

    /// <summary>当前页面依赖的缓存标签（如 <c>bbs:topic:1001</c>）；写入业务数据后可通过 <c>IPublicPageCacheInvalidator</c> 按标签精准驱逐。</summary>
    public IReadOnlyList<string> CacheTags { get; init; } = [];
}

/// <summary>
/// 把已就绪的请求上下文写成响应。阶段 2 第 4 周由主题子系统的 Liquid 渲染器实现（模板层级、布局、视图模型）；
/// 第 3 周是一个占位实现。插件可以替换它。
/// </summary>
public interface IPageRenderer
{
    /// <summary>渲染并写响应（含状态码与 Content-Type）。</summary>
    /// <param name="http">请求。</param>
    /// <param name="request">请求上下文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    Task RenderAsync(HttpContext http, IRequestContext request, CancellationToken cancellationToken = default);

    /// <summary>渲染一个端点自己的页面（账户页等）：模板候选 <c>{template}</c> → <c>page</c> → <c>index</c>，数据以 <c>page.*</c> 给模板。</summary>
    /// <param name="http">请求。</param>
    /// <param name="template">模板名，如 <c>account-login</c>。</param>
    /// <param name="data">模板数据。</param>
    /// <param name="statusCode">响应状态码。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成渲染。</returns>
    Task RenderPageAsync(HttpContext http, string template, IReadOnlyDictionary<string, object?> data, int statusCode = StatusCodes.Status200OK, CancellationToken cancellationToken = default);

    /// <summary>使用显式渲染选项渲染端点自己的页面；通过 <see cref="PageRenderOptions.Cacheable"/> 可声明该公开页参与整页输出缓存与入口极速缓存。</summary>
    /// <param name="http">请求。</param>
    /// <param name="template">模板名。</param>
    /// <param name="data">模板数据。</param>
    /// <param name="options">渲染与公开缓存选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成渲染。</returns>
    Task RenderCustomPageAsync(HttpContext http, string template, IReadOnlyDictionary<string, object?> data, PageRenderOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return RenderPageAsync(http, template, data, options.StatusCode, cancellationToken);
    }
}
