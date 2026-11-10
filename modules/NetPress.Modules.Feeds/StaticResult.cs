using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace NetPress.Modules.Feeds;

/// <summary>一段带缓存头的文本响应（feed）。</summary>
/// <param name="body">内容。</param>
/// <param name="contentType">媒体类型。</param>
/// <param name="cacheControl">匿名响应的缓存策略。</param>
internal sealed class StaticResult(string body, string contentType, string cacheControl) : IResult
{
    /// <inheritdoc />
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = contentType;
        var headers = httpContext.Response.Headers;
        headers.CacheControl = httpContext.User.Identities.Any(static identity => identity.IsAuthenticated)
            ? "private, no-store"
            : cacheControl;
        var vary = headers.GetCommaSeparatedValues(HeaderNames.Vary);
        if (!vary.Contains("*", StringComparer.Ordinal))
        {
            if (!vary.Contains(HeaderNames.Cookie, StringComparer.OrdinalIgnoreCase))
                headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Cookie);
            if (!vary.Contains(HeaderNames.Authorization, StringComparer.OrdinalIgnoreCase))
                headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Authorization);
        }

        if (!HttpMethods.IsHead(httpContext.Request.Method))
            await httpContext.Response.WriteAsync(body, Encoding.UTF8, httpContext.RequestAborted);
    }
}
