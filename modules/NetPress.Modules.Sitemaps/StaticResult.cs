using System.Text;
using Microsoft.AspNetCore.Http;

namespace NetPress.Modules.Sitemaps;

/// <summary>一段带缓存头的文本响应（站点地图、robots.txt）。</summary>
/// <param name="body">内容。</param>
/// <param name="contentType">媒体类型。</param>
/// <param name="maxAge">缓存秒数。</param>
internal sealed class StaticResult(string body, string contentType, int maxAge) : IResult
{
    internal static IResult Sitemap(HttpContext? http, string body, int maxAge)
    {
        const string xml = "application/xml; charset=utf-8";
        if (http is null)
            return new StaticResult(body, xml, maxAge);

        http.Response.Headers.CacheControl = $"public,max-age={maxAge}";
        return TypedResults.Content(body, xml, Encoding.UTF8, StatusCodes.Status200OK);
    }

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
