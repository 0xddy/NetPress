using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Blocks;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

internal static partial class PatternWorkspaceEndpoints
{
    public const string PreviewPath = "/_np/pattern-preview";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(PreviewPath, PreviewAsync).ExcludeFromDescription();
        endpoints.MapGet(DownloadPath, DownloadAsync).ExcludeFromDescription();
        endpoints.MapGet(DownloadSelectionPath, DownloadSelectionAsync).ExcludeFromDescription();
        endpoints.MapPost(ActionPath, SaveAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task<IResult> PreviewAsync(
        HttpContext http,
        PatternWorkspaceService workspace,
        ICapabilityChecker capabilities,
        IBlockRenderer renderer,
        IBlockSanitizer sanitizer,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XFrameOptions = "SAMEORIGIN";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'self' 'unsafe-inline'; img-src 'self' https: data:; font-src 'self'; media-src 'self'; frame-ancestors 'self'; form-action 'none'";
        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();

        if (!await CanBrowseAsync(http, workspace, capabilities, ct))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var name = http.Request.Query["name"].ToString();
        if (name.Length is 0 or > 240 || await workspace.FindAsync(name, ct) is not { } pattern)
            return Results.NotFound();

        var clean = new SanitizeContext(await capabilities.HasAsync(http.User, Capabilities.HtmlUnfiltered, ct)) { AllowCustomCss = true };
        var tree = sanitizer.Sanitize(pattern.Content, clean);
        var options = new BlockRenderOptions
        {
            Preview = true,
            ProcessShortcodes = false,
            Context = new Dictionary<string, object?> { [BlockContextKeys.PatternThumbnail] = true },
        };
        var result = await renderer.RenderDocumentAsync(tree, options, ct);
        var styles = string.Join('\n', result.Styles).Replace("</style", "<\\/style", StringComparison.OrdinalIgnoreCase);
        var lang = WebUtility.HtmlEncode(CultureInfo.CurrentUICulture.Name);
        var styleUrl = WebUtility.HtmlEncode(AdminImportMap.CanvasStyle);
        var frameCss = http.Request.Query["thumbnail"] == "true" ? "html{overflow:hidden}" : "";
        var document = $$"""
            <!doctype html><html lang="{{lang}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <style>@import url("{{styleUrl}}") layer(np-pattern-theme);{{PreviewCss}}{{frameCss}}{{styles}}</style></head>
            <body class="npe-canvas"><main data-np-pattern-preview inert>{{result.Html.Value}}</main></body></html>
            """;
        return Results.Content(document, "text/html; charset=utf-8");
    }

    // 全宽块铺到预览边缘，约束布局内的内容仍沿用主题留白。手机画布缩减的是根留白。
    private const string PreviewCss = """
        body {
            --np-pattern-root-left: var(--np-layout-padding-left-offset, var(--np-layout-padding-left, var(--np-parent-padding-left, 0px)));
            --np-pattern-root-right: var(--np-layout-padding-right-offset, var(--np-layout-padding-right, var(--np-parent-padding-right, 0px)));
            --np-pattern-left: var(--np-pattern-root-left);
            --np-pattern-right: var(--np-pattern-root-right);
            margin: 0;
            padding-left: var(--np-pattern-left);
            padding-right: var(--np-pattern-right);
        }
        @media (max-width: 380px) {
            body {
                --np-pattern-left: min(5vw, var(--np-pattern-root-left));
                --np-pattern-right: min(5vw, var(--np-pattern-root-right));
            }
        }
        :where([data-np-pattern-preview] > .alignfull) {
            width: auto;
            margin-left: calc(-1 * var(--np-pattern-left));
            margin-right: calc(-1 * var(--np-pattern-right));
        }
        :where([data-np-pattern-preview] > .alignfull.is-layout-constrained:not(.np-has-inline-padding)) {
            padding-left: var(--np-pattern-left);
            padding-right: var(--np-pattern-right);
        }
        [data-np-pattern-preview] :where(figure.np-video:empty, .np-image img[src=""]) {
            background: linear-gradient(to top right, transparent 49.85%, #d3d3d3 50%, transparent 50.15%) #e5e5e5;
        }
        :where([data-np-pattern-preview] figure.np-video:empty) {
            aspect-ratio: 5 / 2;
        }
        :where([data-np-pattern-preview] .np-image img[src=""]) {
            content: url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 4 3'/%3E");
            display: block;
            width: 100%;
            aspect-ratio: 4 / 3;
        }
        [data-np-pattern-preview] .np-audio audio {
            min-width: 0;
            max-width: 100%;
        }
        @media (max-width: 781px) {
            [data-np-pattern-preview] .np-columns:not(.is-not-stacked-on-mobile) {
                flex-wrap: wrap;
            }
            [data-np-pattern-preview] .np-columns:not(.is-not-stacked-on-mobile) > .np-column {
                flex-basis: 100% !important;
            }
        }
        """;

    private static async ValueTask<bool> CanBrowseAsync(
        HttpContext http, PatternWorkspaceService workspace, ICapabilityChecker capabilities, CancellationToken ct)
    {
        foreach (var capability in workspace.BrowseCapabilities())
        {
            if (await capabilities.HasAsync(http.User, capability, ct))
                return true;
        }
        return false;
    }
}
