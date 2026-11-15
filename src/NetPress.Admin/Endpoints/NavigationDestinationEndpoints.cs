using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Kernel.Shells;
using NetPress.Routing;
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
        IPermalinkRouter router, ShellBuildContext shell, string? type, long? id, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();

        if (type is not null || id is not null)
        {
            if (type is null || id is not > 0)
                return Results.BadRequest();
            if (await FindContentAsync(type, id.Value) is not { } content)
                return Response();
            var viewUrl = content.IsPublished ? router.PermalinkFor(content) : null;
            return Response(viewUrl, await ContentEditorAsync(content));
        }

        var homeUrl = site.Current.Absolute("/");
        var reading = await options.ReadingAsync(ct);
        if (reading.FrontPage == FrontPageMode.Page && reading.FrontPageId is { } frontPageId)
        {
            var canReadSettings = await capabilities.HasAsync(http.User, Capabilities.SiteSettings, ct);
            var editUrl = canReadSettings && await FindContentAsync("page", frontPageId) is { IsPublished: true } frontPage
                ? await ContentEditorAsync(frontPage) : null;
            return Response(homeUrl, editUrl);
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

        async Task<Content?> FindContentAsync(string targetType, long targetId) =>
            types.Find(targetType) is { } definition && definition.Has(ContentFeature.Body) &&
            await contents.GetAsync(targetId, ct) is { } target && target.Type == targetType && target.Status != ContentStatus.Trashed ? target : null;

        async Task<string?> ContentEditorAsync(Content target) =>
            await authorizer.CanAsync(http.User, ContentOperation.Edit, target, ct)
                ? AdminPaths.ContentEdit(target.Type, target.Id) + QueryString.Create("editor", "block") : null;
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
