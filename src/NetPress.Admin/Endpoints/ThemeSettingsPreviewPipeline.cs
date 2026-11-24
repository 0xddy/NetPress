using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Kernel.Shells;
using NetPress.Media;
using NetPress.Rendering;
using NetPress.Routing;
using NetPress.Sites;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>仅在当前请求上应用主题设置草稿，再交给正常前台控制器渲染。</summary>
internal sealed class ThemeSettingsPreviewPipeline : IShellPipelineContributor
{
    public const string Path = "/_np/theme-settings-preview";
    internal const int MaxPreviewBodyBytes = 256 * 1024;
    private const string PaletteHeader = "X-NetPress-Preview-Palette";

    // 在路由端点和公开缓存之后、前端控制器之前。公开缓存看到的是预览专用 POST。
    public int Order => int.MaxValue - 2;

    public void Configure(IApplicationBuilder app, ShellBuildContext context)
    {
        app.Use(async (http, next) =>
        {
            if (http.Request.Path != Path)
            {
                await next(http);
                return;
            }

            await PreviewAsync(http, next, context.Descriptor.Theme);
        });
    }

    private static async Task PreviewAsync(HttpContext http, RequestDelegate next, string? activeTheme)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XFrameOptions = "SAMEORIGIN";
        var ct = http.RequestAborted;
        var services = http.RequestServices;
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
        var capabilities = services.GetRequiredService<ICapabilityChecker>();
        if (!await capabilities.HasAsync(http.User, Capabilities.SiteThemes, ct))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit)
        {
            bodyLimit.MaxRequestBodySize = MaxPreviewBodyBytes;
        }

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

        var theme = form["theme"].ToString();
        var target = form["target"].ToString();
        if (target is not ("home" or "post" or "page" or "book" or "specimen"))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var specimenType = target == "specimen" ? form["previewBlockType"].ToString() : null;
        var editable = target is "book" or "specimen" ? services.GetRequiredService<IBlockGlobalStyleDrafts>().Properties : null;
        if (specimenType is not null && (editable is null || !editable.TryGetValue(specimenType, out var properties) || properties.Count == 0))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        SiteInfo? identity = null;
        const string identityPrefix = SiteIdentityPreviewPipeline.StylePreviewPrefix;
        if (form.ContainsKey(identityPrefix + "name"))
        {
            if (!await capabilities.HasAsync(http.User, Capabilities.SiteSettings, ct))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if ((identity = SiteIdentityPreviewPipeline.ReadDraft(http, form, identityPrefix)) is null)
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
        }
        if (await ApplyDraftAsync(http, form, activeTheme) is { } status)
        {
            http.Response.StatusCode = status;
            return;
        }

        http.Features.Get<IPageCacheFeature>()?.Exclude();
        using var identityScope = SiteIdentityPreviewPipeline.UseDraft(http, identity);
        if (form.ContainsKey("styleSection"))
        {
            var origins = services.GetRequiredService<IThemePalette>().Origins;
            var slugs = origins.ThemeColors.Concat(origins.CustomColors).Concat(origins.DefaultColors)
                .Select(static preset => preset.Slug)
                .Where(static slug => slug.Length is > 0 and <= 64 && slug.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-'))
                .Distinct(StringComparer.Ordinal)
                .Take(96);
            http.Response.Headers[PaletteHeader] = string.Join(',', slugs);
        }
        if (editable is not null)
        {
            var registry = services.GetRequiredService<IBlockRegistry>();
            var translator = services.GetRequiredService<IStringLocalizer>();
            var palette = services.GetRequiredService<IThemePalette>();
            var media = services.GetService<IMediaLibrary>();
            const string twentyTwentyFive = "/_themes/twentytwentyfive/current/";
            var hasThemeSamples = InheritsTheme(services.GetRequiredService<IThemeCatalog>(), theme, "twentytwentyfive");
            string[] images = hasThemeSamples
                ? [twentyTwentyFive + "images/botany-flowers.webp", twentyTwentyFive + "images/botany-flowers-closeup.webp"]
                : media is null ? [] : (await media.QueryAsync(new MediaQuery { MimePrefix = "image/", PageSize = 2 }, ct))
                    .Items.Select(item => media.UrlFor(item, "medium")).ToArray();
            var audio = await SampleMediaAsync(media, "audio/", ct);
            var video = await SampleMediaAsync(media, "video/", ct);
            var audioUrl = audio?.Url ?? (hasThemeSamples ? twentyTwentyFive + "samples/style-book.mp3" : null);
            var videoSample = (
                Url: video?.Url ?? (hasThemeSamples ? twentyTwentyFive + "samples/style-book.mp4" : null),
                Poster: video is null && hasThemeSamples ? images[0] : null);
            var data = await ThemeStyleBook.DataAsync(http, registry, translator, editable, palette, images, audio?.Id, audioUrl, videoSample, specimenType);
            var template = specimenType is null ? "theme-style-book" : "theme-style-block";
            await services.GetRequiredService<IPageRenderer>().RenderPageAsync(http, template, data, cancellationToken: ct);
            return;
        }

        var destination = await SamplePathAsync(services, target, ct);
        var request = http.Request;
        var originalPath = request.Path;
        var originalQuery = request.QueryString;
        try
        {
            request.Path = destination;
            request.QueryString = QueryString.Empty;
            request.Method = HttpMethods.Get;
            await next(http);
        }
        finally
        {
            request.Path = originalPath;
            request.QueryString = originalQuery;
            request.Method = HttpMethods.Post;
        }
    }

    /// <summary>应用当前主题的请求级草稿，返回校验失败的 HTTP 状态码。</summary>
    internal static async Task<int?> ApplyDraftAsync(HttpContext http, IFormCollection form, string? activeTheme)
    {
        var theme = form["theme"].ToString();
        if (theme.Length == 0 || theme != activeTheme)
            return StatusCodes.Status400BadRequest;

        var ct = http.RequestAborted;
        var services = http.RequestServices;
        var settings = services.GetRequiredService<ThemeSettingsService>();
        if (await settings.LoadPreviewAsync(theme, ct) is not { } model)
            return StatusCodes.Status404NotFound;

        var fields = settings.ParseOptions(model, form);
        var preview = services.GetService<IThemeSettingsPreview>();
        var draft = fields.IsValid ? await settings.DesignDraftAsync(model, form, fields, previewing: true, ct) : null;
        return draft is null || preview is null || (await preview.ApplyAsync(http, theme, draft, ct)).Vetoed
            ? StatusCodes.Status422UnprocessableEntity : null;
    }

    private static async Task<MediaItem?> SampleMediaAsync(IMediaLibrary? media, string mimePrefix, CancellationToken ct)
    {
        if (media is null)
            return null;
        var items = (await media.QueryAsync(new MediaQuery { MimePrefix = mimePrefix, PageSize = 1 }, ct)).Items;
        return items.Count == 0 ? null : items[0];
    }

    private static bool InheritsTheme(IThemeCatalog catalog, string themeId, string ancestorId)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var current = catalog.Find(themeId); current is not null && visited.Add(current.Id); current = current.Parent is { } parent ? catalog.Find(parent) : null)
        {
            if (string.Equals(current.Id, ancestorId, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static async Task<PathString> SamplePathAsync(IServiceProvider services, string target, CancellationToken ct)
    {
        if (target == "home")
        {
            return new PathString("/");
        }

        var router = services.GetRequiredService<IPermalinkRouter>();
        var samples = await services.GetRequiredService<IContentStore>().QueryAsync(
            new ContentQuery { Types = [target], Statuses = [ContentStatus.Published], PageSize = 5 }, ct);
        var path = samples.Items.Select(router.PermalinkFor).FirstOrDefault(static url => url is not null);
        return path is null ? new PathString("/") : PathString.FromUriComponent(path);
    }
}
