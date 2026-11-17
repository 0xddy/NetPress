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

/// <summary>用请求级站点标识及样式草稿渲染实际首页，草稿不进入访客或区块缓存。</summary>
internal sealed class SiteIdentityPreviewPipeline : IShellPipelineContributor
{
    internal const string Path = "/_np/site-identity-preview";
    internal const string StylePreviewPrefix = "identity.";
    public int Order => int.MaxValue - 2;

    public void Configure(IApplicationBuilder app, ShellBuildContext context) =>
        app.Use((http, next) => http.Request.Path == Path ? PreviewAsync(http, next, context.Descriptor.Theme) : next(http));

    private static async Task PreviewAsync(HttpContext http, RequestDelegate next, string? activeTheme)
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
            limit.MaxRequestBodySize = ThemeSettingsPreviewPipeline.MaxPreviewBodyBytes;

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

        if (ReadDraft(http, form, "") is not { } draft)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (form.ContainsKey("theme") && await ThemeSettingsPreviewPipeline.ApplyDraftAsync(http, form, activeTheme) is { } status)
        {
            http.Response.StatusCode = status;
            return;
        }

        var request = http.Request;
        var path = request.Path;
        var query = request.QueryString;
        http.Features.Get<IPageCacheFeature>()?.Exclude();
        using var identity = UseDraft(http, draft);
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
        }
    }

    /// <summary>校验预览表单的标识值，保留站点的其余数据。</summary>
    internal static SiteInfo? ReadDraft(HttpContext http, IFormCollection form, string prefix)
    {
        var name = form[prefix + "name"].ToString();
        var description = form[prefix + "description"].ToString();
        if (name.Length > 200 || description.Length > 1000 ||
            !Id(form[prefix + "logoId"].ToString(), out var logo) || !Id(form[prefix + "iconId"].ToString(), out var icon))
        {
            return null;
        }

        var site = http.RequestServices.GetRequiredService<ISiteInfo>().Current;
        return site with { Name = name, Description = description, LogoId = logo == 0 ? null : logo, IconId = icon == 0 ? null : icon };
    }

    /// <summary>只在渲染期间提供草稿标识，退出时恢复请求原值。</summary>
    internal static IDisposable? UseDraft(HttpContext http, SiteInfo? draft)
    {
        if (draft is null)
            return null;
        var previous = http.Features.Get<SiteInfo>();
        http.Features.Set(draft);
        return new IdentityScope(http, previous);
    }

    private sealed class IdentityScope(HttpContext http, SiteInfo? previous) : IDisposable
    {
        public void Dispose() => http.Features.Set(previous);
    }

    private static bool Id(string text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 0;
}
