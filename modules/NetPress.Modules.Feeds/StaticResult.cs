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
    internal static IResult Create(HttpContext? http, string body, string contentType, string cacheControl)
    {
        if (http is null || !CacheControlHeaderValue.TryParse(cacheControl, out var visibility) ||
            !visibility.Public || visibility.Private || visibility.NoStore || visibility.NoCache ||
            http.User.Identities.Any(static identity => identity.IsAuthenticated) ||
            http.Request.Headers.ContainsKey(HeaderNames.Cookie) || http.Request.Headers.ContainsKey(HeaderNames.Authorization))
        {
            return new StaticResult(body, contentType, cacheControl);
        }

        ApplyHeaders(http, cacheControl);
        return TypedResults.Content(body, contentType, Encoding.UTF8, StatusCodes.Status200OK);
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = contentType;
        ApplyHeaders(httpContext, httpContext.User.Identities.Any(static identity => identity.IsAuthenticated)
            ? "private, no-store"
            : cacheControl);
        if (!HttpMethods.IsHead(httpContext.Request.Method))
            await httpContext.Response.WriteAsync(body, Encoding.UTF8, httpContext.RequestAborted);
    }

    private static void ApplyHeaders(HttpContext http, string cacheControl)
    {
        var headers = http.Response.Headers;
        headers.CacheControl = cacheControl;
        var vary = headers.GetCommaSeparatedValues(HeaderNames.Vary);
        if (!vary.Contains("*", StringComparer.Ordinal))
        {
            if (!vary.Contains(HeaderNames.Cookie, StringComparer.OrdinalIgnoreCase))
                headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Cookie);
            if (!vary.Contains(HeaderNames.Authorization, StringComparer.OrdinalIgnoreCase))
                headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Authorization);
        }
    }
}
