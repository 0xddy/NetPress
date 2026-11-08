using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Kernel.Shells;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

internal static class NavigationDestinationEndpoints
{
    internal static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/v1/admin/editor/navigation-destination", ReadAsync).ExcludeFromDescription();

    private static async Task<IResult> ReadAsync(
        HttpContext http, ISiteInfo site, ISiteOptions options, IContentStore contents,
        IContentTypeRegistry types, IContentAuthorizer authorizer, ICapabilityChecker capabilities,
        ShellBuildContext shell, string? type, long? id, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();

        if (type is not null || id is not null)
        {
            if (type is null || id is not > 0)
                return Results.BadRequest();
            return Response(editUrl: await ContentEditorAsync(type, id.Value));
        }

        var homeUrl = site.Current.Absolute("/");
        var reading = await options.ReadingAsync(ct);
        if (reading.FrontPage == FrontPageMode.Page && reading.FrontPageId is { } frontPageId)
        {
            var canReadSettings = await capabilities.HasAsync(http.User, Capabilities.SiteSettings, ct);
            return Response(homeUrl, canReadSettings ? await ContentEditorAsync("page", frontPageId, publishedOnly: true) : null);
        }

        if (shell.Descriptor.Theme is not { } theme ||
            !await capabilities.HasAsync(http.User, Capabilities.SiteThemes, ct) ||
            http.RequestServices.GetService<IVisualTemplateStore>() is not { } visuals ||
            await visuals.OpenFrontPageAsync(ct) is not { } template)
        {
            return Response(homeUrl);
        }

        var editTemplate = AdminPaths.ThemeTemplateWorkspace(theme) + "/edit" + QueryString.Create("path", template.Path);
        return Response(homeUrl, editTemplate);

        async Task<string?> ContentEditorAsync(string targetType, long targetId, bool publishedOnly = false)
        {
            if (types.Find(targetType) is not { } definition || !definition.Has(ContentFeature.Body) ||
                await contents.GetAsync(targetId, ct) is not { } target || target.Type != targetType ||
                target.Status == ContentStatus.Trashed || publishedOnly && !target.IsPublished ||
                !await authorizer.CanAsync(http.User, ContentOperation.Edit, target, ct))
            {
                return null;
            }
            return AdminPaths.ContentEdit(targetType, targetId) + QueryString.Create("editor", "block");
        }
    }

    private static IResult Response(string? viewUrl = null, string? editUrl = null) =>
        Results.Json(new NavigationDestination { ViewUrl = viewUrl, EditUrl = editUrl }, NavigationDestinationJson.Default.NavigationDestination);
}

internal sealed class NavigationDestination
{
    public string? ViewUrl { get; set; }
    public string? EditUrl { get; set; }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(NavigationDestination))]
internal sealed partial class NavigationDestinationJson : JsonSerializerContext;
