using System.Text;
using Microsoft.AspNetCore.Http;

namespace NetPress.Modules.Sitemaps;

/// <summary>一段带缓存头的文本响应（站点地图、robots.txt）。</summary>
/// <param name="body">内容。</param>
/// <param name="contentType">媒体类型。</param>
/// <param name="maxAge">缓存秒数。</param>
internal sealed class StaticResult(string body, string contentType, int maxAge) : IResult
{
    /// <inheritdoc />
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = contentType;
        httpContext.Response.Headers.CacheControl = $"public,max-age={maxAge}";
        await httpContext.Response.WriteAsync(body, Encoding.UTF8, httpContext.RequestAborted);
    }
}
