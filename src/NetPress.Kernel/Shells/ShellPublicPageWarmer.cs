using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Sites;

namespace NetPress.Kernel.Shells;

/// <summary>在当前站点进程内发起匿名公开 GET 请求以预热或静默刷新页面缓存。</summary>
internal sealed class ShellPublicPageWarmer(ShellBuildContext buildContext, IServiceProvider shellServices) : IPublicPageWarmer
{
    private static readonly EmptyBodyDetection EmptyBody = new();

    public Task<int> WarmAsync(string path, CancellationToken cancellationToken = default) =>
        SendAsync(path, revalidate: false, cancellationToken);

    public Task<int> RevalidateAsync(string path, CancellationToken cancellationToken = default) =>
        SendAsync(path, revalidate: true, cancellationToken);

    private async Task<int> SendAsync(string path, bool revalidate, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\\') || path.Any(char.IsControl))
        {
            throw new ArgumentException("预热路径必须是以单斜杠开头的合法站内路径。", nameof(path));
        }

        var shellHost = buildContext.HostServices.GetService<ShellHost>();
        if (shellHost is null || !shellHost.IsReady)
        {
            return StatusCodes.Status503ServiceUnavailable;
        }

        var http = new DefaultHttpContext
        {
            RequestServices = buildContext.HostServices,
            RequestAborted = cancellationToken,
        };
        http.Features.Set<IHttpRequestBodyDetectionFeature>(EmptyBody);
        http.Request.Method = HttpMethods.Get;

        var (scheme, host) = ResolveOrigin();
        http.Request.Scheme = scheme;
        http.Request.Host = host;

        var question = path.IndexOf('?', StringComparison.Ordinal);
        var rawPath = question < 0 ? path : path[..question];
        http.Request.Path = PathString.FromUriComponent(rawPath);
        http.Request.QueryString = question < 0 ? QueryString.Empty : new QueryString(path[question..]);
        http.Request.Headers.AcceptEncoding = "br, gzip";
        if (revalidate)
        {
            http.Request.Headers.CacheControl = "no-cache";
        }
        http.Response.Body = Stream.Null;

        var accessor = shellServices.GetService<IHttpContextAccessor>() ?? buildContext.HostServices.GetService<IHttpContextAccessor>();
        var previous = accessor?.HttpContext;
        accessor?.HttpContext = http;

        try
        {
            var middleware = new ShellMiddleware(static context =>
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }, shellHost);
            await middleware.InvokeAsync(http);
            return http.Response.StatusCode;
        }
        finally
        {
            accessor?.HttpContext = previous;
        }
    }

    private (string Scheme, HostString Host) ResolveOrigin()
    {
        var rawUrl = shellServices.GetService<ISiteInfo>()?.Current.Url;
        if (!string.IsNullOrWhiteSpace(rawUrl)
            && Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https"
            && !string.IsNullOrEmpty(uri.Authority))
        {
            return (uri.Scheme, HostString.FromUriComponent(uri.Authority));
        }

        return ("http", new HostString("localhost"));
    }

    private sealed class EmptyBodyDetection : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => false;
    }
}
