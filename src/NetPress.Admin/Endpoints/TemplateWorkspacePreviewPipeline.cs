using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Services;
using NetPress.Caching;
using NetPress.Kernel.Shells;
using NetPress.Rendering;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

internal sealed class TemplateWorkspacePreviewPipeline : IShellPipelineContributor
{
    public const string Path = "/_np/theme-template-preview";
    public const string SitePath = "/_np/site-preview";

    public int Order => int.MaxValue - 2;

    public void Configure(IApplicationBuilder app, ShellBuildContext context)
    {
        app.Use(async (http, next) =>
        {
            if (http.Request.Path == Path)
            {
                await PreviewAsync(http, next, context.Descriptor.Theme);
                return;
            }
            if (http.Request.Path == SitePath)
            {
                await SitePreviewAsync(http, next);
                return;
            }

            await next(http);
        });
    }

    private static async Task SitePreviewAsync(HttpContext http, RequestDelegate next)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XFrameOptions = "SAMEORIGIN";
        http.Response.Headers["X-Robots-Tag"] = "noindex";
        if (!HttpMethods.IsGet(http.Request.Method))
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
        if (!await services.GetRequiredService<ICapabilityChecker>().HasAsync(http.User, Capabilities.SiteThemes, ct))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        http.Features.Get<IPageCacheFeature>()?.Exclude();
        using var identity = SiteIdentityPreviewPipeline.UseDraft(http, services.GetRequiredService<ISiteInfo>().Current);
        var originalPath = http.Request.Path;
        var originalQuery = http.Request.QueryString;
        try
        {
            http.Request.Path = "/";
            http.Request.QueryString = QueryString.Empty;
            await next(http);
        }
        finally
        {
            http.Request.Path = originalPath;
            http.Request.QueryString = originalQuery;
        }
    }

    private static async Task PreviewAsync(HttpContext http, RequestDelegate next, string? activeTheme)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XFrameOptions = "SAMEORIGIN";
        http.Response.Headers["X-Robots-Tag"] = "noindex";
        if (!HttpMethods.IsGet(http.Request.Method))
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
        if (!await services.GetRequiredService<ICapabilityChecker>().HasAsync(http.User, Capabilities.SiteThemes, ct))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var workspace = services.GetRequiredService<TemplateWorkspaceService>();
        var path = http.Request.Query["path"].ToString();
        var entries = activeTheme is null || path.Length is 0 or > 512 ? null : await workspace.ListAsync(activeTheme, ct);
        var template = entries?.FirstOrDefault(entry => entry.File.Path == path);
        if (template is not null && path.EndsWith(".liquid", StringComparison.Ordinal))
            template = entries?.FirstOrDefault(entry => entry.File.Overridden && entry.File.Path == System.IO.Path.ChangeExtension(path, ".json")) ?? template;
        if (template is null && path.EndsWith(".json", StringComparison.Ordinal))
            template = entries?.FirstOrDefault(entry => entry.File.Path == System.IO.Path.ChangeExtension(path, ".liquid"));
        if (template is null)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        http.Features.Get<IPageCacheFeature>()?.Exclude();
        var sample = template.DirectoryUsesExamples && http.Request.Query["examples"] == "1" ? null : await workspace.SampleAsync(template, ct);
        http.Features.Set<ITemplatePreviewFeature>(new TemplatePreview(template.File.Path, UseExamples: sample is null));
        var originalPath = http.Request.Path;
        var originalQuery = http.Request.QueryString;
        try
        {
            if (sample is not { } route)
            {
                // 在模板结构画布中渲染示例区块，主查询与主题样式仍按页面渲染规则处理。
                await services.GetRequiredService<IPageRenderer>().RenderPageAsync(http, template.Name,
                    new Dictionary<string, object?>(StringComparer.Ordinal), cancellationToken: ct);
                return;
            }

            http.Request.Path = route.Path;
            http.Request.QueryString = route.Query;
            await next(http);
        }
        finally
        {
            http.Request.Path = originalPath;
            http.Request.QueryString = originalQuery;
            http.Features.Set<ITemplatePreviewFeature>(null);
        }
    }

    private sealed record TemplatePreview(string TemplatePath, bool UseExamples) : ITemplatePreviewFeature;
}
