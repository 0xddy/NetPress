using Microsoft.AspNetCore.Http;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 后台长耗时运维动作的显式响应头契约（<c>X-NetPress-Long-Op: 1</c> / <c>0</c>），供浏览器端监控识别并豁免或否定慢接口豁免。
/// </summary>
internal static class LongOperationHeaders
{
    /// <summary>长操作标记响应头名。</summary>
    public const string HeaderName = "X-NetPress-Long-Op";

    /// <summary>确认属于长操作的响应头值。</summary>
    public const string HeaderValue = "1";

    /// <summary>确认不属于长操作的响应头值（用于直连多路复用响应覆盖前端兜底白名单）。</summary>
    public const string NormalValue = "0";

    private static readonly object DecisionKey = new();

    /// <summary>
    /// 在响应开始写出前登记回调：仅当最终状态码属于成功或重定向范围（2xx/3xx）时输出 <c>X-NetPress-Long-Op: 1</c>，
    /// 避免在未授权、校验失败或服务端异常（4xx/5xx）时提前写入或泄露标记头。
    /// </summary>
    /// <param name="response">当前 HTTP 响应。</param>
    public static void Mark(HttpResponse response) => SetDecision(response, HeaderValue);

    /// <summary>
    /// 将当前授权响应标记为普通（非长操作）响应（<c>X-NetPress-Long-Op: 0</c>），使直连 AJAX 请求优先遵循服务端分类结论。
    /// </summary>
    /// <param name="response">当前 HTTP 响应。</param>
    public static void MarkNormal(HttpResponse response) => SetDecision(response, NormalValue);

    /// <summary>
    /// 若当前响应尚未标记为长操作且处于成功状态范围（&lt; 400），则补标记为普通响应（<c>X-NetPress-Long-Op: 0</c>）。
    /// </summary>
    /// <param name="response">当前 HTTP 响应。</param>
    public static void MarkNormalIfUnmarked(HttpResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.StatusCode is >= StatusCodes.Status200OK and < StatusCodes.Status400BadRequest
            && !response.HttpContext.Items.ContainsKey(DecisionKey))
        {
            SetDecision(response, NormalValue);
        }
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
