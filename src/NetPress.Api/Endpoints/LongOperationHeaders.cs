using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace NetPress.Api.Endpoints;

/// <summary>
/// REST API 长耗时运维端点的显式响应头契约（<c>X-NetPress-Long-Op: 1</c> / <c>0</c>），供浏览器端监控识别并豁免或否定慢接口豁免。
/// </summary>
internal static class LongOperationHeaders
{
    /// <summary>长操作标记响应头名。</summary>
    public const string HeaderName = "X-NetPress-Long-Op";

    /// <summary>确认属于长操作的响应头值。</summary>
    public const string HeaderValue = "1";

    /// <summary>确认不属于长操作的响应头值。</summary>
    public const string NormalValue = "0";

    private static readonly object DecisionKey = new();

    /// <summary>
    /// 在响应开始写出前登记回调：仅当最终状态码属于成功或重定向范围（2xx/3xx）时输出 <c>X-NetPress-Long-Op: 1</c>，
    /// 兼容流式响应写入并防止在 4xx/5xx 失败响应上输出标记头。
    /// </summary>
    /// <param name="response">当前 HTTP 响应。</param>
    public static void Mark(HttpResponse response) => SetDecision(response, HeaderValue);

    /// <summary>
    /// 将当前授权响应标记为普通（非长操作）响应（<c>X-NetPress-Long-Op: 0</c>）。
    /// </summary>
    /// <param name="response">当前 HTTP 响应。</param>
    public static void MarkNormal(HttpResponse response) => SetDecision(response, NormalValue);

    /// <summary>
    /// 为通过前置权限过滤器的端点挂接长操作响应头标记（应链在 <c>RequireCapability</c> 之后）。
    /// </summary>
    /// <typeparam name="TBuilder">端点或分组构建器。</typeparam>
    /// <param name="builder">端点构建器。</param>
    /// <returns>同一个构建器。</returns>
    public static TBuilder MarkLongOperation<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddEndpointFilter(static (context, next) =>
        {
            Mark(context.HttpContext.Response);
            return next(context);
        });
        return builder;
    }

    private static void SetDecision(HttpResponse response, string value)
    {
        ArgumentNullException.ThrowIfNull(response);
        var items = response.HttpContext.Items;
        var registered = items.ContainsKey(DecisionKey);
        items[DecisionKey] = value;
        if (registered)
        {
            return;
        }

        response.OnStarting(static state =>
        {
            var httpResponse = (HttpResponse)state;
            if (httpResponse.StatusCode is >= StatusCodes.Status200OK and < StatusCodes.Status400BadRequest
                && httpResponse.HttpContext.Items.TryGetValue(DecisionKey, out var raw)
                && raw is string decision)
            {
                httpResponse.Headers[HeaderName] = decision;
            }

            return Task.CompletedTask;
        }, response);
    }
}
