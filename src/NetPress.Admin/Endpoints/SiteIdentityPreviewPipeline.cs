using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Kernel.Shells;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>用请求级站点标识渲染实际首页，草稿不进入访客或区块缓存。</summary>
internal sealed class SiteIdentityPreviewPipeline : IShellPipelineContributor
{
    internal const string Path = "/_np/site-identity-preview";
    public int Order => int.MaxValue - 2;

    public void Configure(IApplicationBuilder app, ShellBuildContext context) =>
        app.Use((http, next) => http.Request.Path == Path ? PreviewAsync(http, next) : next(http));

    private static async Task PreviewAsync(HttpContext http, RequestDelegate next)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XFrameOptions = "SAMEORIGIN";
        if (!HttpMethods.IsPost(http.Request.Method) || !http.Request.HasFormContentType)
        {
            http.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var services = http.RequestServices;
        var ct = http.RequestAborted;
        var capabilities = services.GetRequiredService<ICapabilityChecker>();
        if (!await capabilities.HasAsync(http.User, Capabilities.SiteThemes, ct) ||
            !await capabilities.HasAsync(http.User, Capabilities.SiteSettings, ct))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = 16 * 1024;

        IFormCollection form;
        try
        {
            await services.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
            form = await http.Request.ReadFormAsync(ct);
        }
        catch (AntiforgeryValidationException)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var name = form["name"].ToString();
        var description = form["description"].ToString();
        if (name.Length > 200 || description.Length > 1000 ||
            !Id(form["logoId"].ToString(), out var logo) || !Id(form["iconId"].ToString(), out var icon))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var site = services.GetRequiredService<ISiteInfo>().Current;
        var previous = http.Features.Get<SiteInfo>();
        var request = http.Request;
        var path = request.Path;
        var query = request.QueryString;
        http.Features.Get<IPageCacheFeature>()?.Exclude();
        http.Features.Set(site with { Name = name, Description = description, LogoId = logo == 0 ? null : logo, IconId = icon == 0 ? null : icon });
        try
        {
            request.Path = "/";
            request.QueryString = QueryString.Empty;
            request.Method = HttpMethods.Get;
            await next(http);
        }
        finally
        {
            request.Path = path;
            request.QueryString = query;
            request.Method = HttpMethods.Post;
            http.Features.Set(previous);
        }
    }

    private static bool Id(string text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 0;
}
