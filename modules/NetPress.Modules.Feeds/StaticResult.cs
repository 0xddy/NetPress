using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace NetPress.Modules.Feeds;

/// <summary>一段带缓存头的文本响应（feed）。</summary>
/// <param name="body">内容。</param>
/// <param name="contentType">媒体类型。</param>
/// <param name="cacheControl">缓存策略。</param>
/// <param name="varyByCookie">输出是否取决于密码 cookie。</param>
internal sealed class StaticResult(string body, string contentType, string cacheControl, bool varyByCookie) : IResult
{
    /// <inheritdoc />
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = contentType;
        var headers = httpContext.Response.Headers;
        headers.CacheControl = cacheControl;
        if (varyByCookie && !headers.GetCommaSeparatedValues(HeaderNames.Vary).Any(static value =>
                value == "*" || string.Equals(value, HeaderNames.Cookie, StringComparison.OrdinalIgnoreCase)))
        {
            headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Cookie);
        }

        await httpContext.Response.WriteAsync(body, Encoding.UTF8, httpContext.RequestAborted);
    }
}
