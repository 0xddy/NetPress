using Microsoft.AspNetCore.Http;
using NetPress.Routing;

namespace NetPress.Rendering;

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
}
