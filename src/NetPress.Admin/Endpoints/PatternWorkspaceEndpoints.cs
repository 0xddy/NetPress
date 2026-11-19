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
        var result = await renderer.RenderDocumentAsync(tree, new BlockRenderOptions { Preview = true, ProcessShortcodes = false }, ct);
        var styles = string.Join('\n', result.Styles).Replace("</style", "<\\/style", StringComparison.OrdinalIgnoreCase);
        var lang = WebUtility.HtmlEncode(CultureInfo.CurrentUICulture.Name);
        var styleUrl = WebUtility.HtmlEncode(AdminImportMap.CanvasStyle);
        var frameCss = http.Request.Query["thumbnail"] == "true" ? "html{overflow:hidden}" : "";
        var document = $$"""
            <!doctype html><html lang="{{lang}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <style>@import url("{{styleUrl}}") layer(np-pattern-theme);body{margin:0}{{frameCss}}{{styles}}</style></head>
            <body class="npe-canvas"><main data-np-pattern-preview inert>{{result.Html.Value}}</main></body></html>
            """;
        return Results.Content(document, "text/html; charset=utf-8");
    }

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
