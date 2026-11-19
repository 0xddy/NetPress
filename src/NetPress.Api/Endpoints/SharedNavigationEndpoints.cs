using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Menus;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>共享导航沿用内容接口的读写和修订；这里处理经典菜单导入与从已保存菜单创建副本。</summary>
internal static class SharedNavigationEndpoints
{
    internal static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/navigation-menus").RequireCapability(Capabilities.SiteThemes);
        group.MapPost("/import-classic/{id:long}", ImportAsync).WithName("ImportClassicNavigationMenu");
        group.MapPost("/{id:long}/duplicate", DuplicateAsync).WithName("DuplicateSharedNavigationMenu");
    }

    private static async Task<IResult> ImportAsync(long id, HttpContext http, IContentTypeRegistry types, IMenuStore menus,
        IContentStore contents, ITermStore terms, IPermalinkRouter router, ContentJson writer, ICapabilityChecker checker, CancellationToken cancellationToken)
    {
        if (types.Find(NavigationContent.Type) is null || await menus.GetAsync(id, cancellationToken) is not { } menu)
            return Results.NotFound();
        var items = await menu.ResolveItemsAsync(contents, terms, router, cancellationToken);
        return await CreateAsync(http, contents, writer, checker, menu.Name, ContentStatus.Draft, NavigationContent.FromClassicMenu(items), cancellationToken);
    }

    private static async Task<IResult> DuplicateAsync(long id, HttpContext http, IContentTypeRegistry types, IContentStore contents,
        ContentJson writer, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (types.Find(NavigationContent.Type) is null || await contents.GetAsync(id, cancellationToken) is not { Type: NavigationContent.Type } menu ||
            menu.Status == ContentStatus.Trashed)
        {
            return Results.NotFound();
        }
        if (Etags.PreconditionFails(http, menu.Version))
            return Problems.PreconditionFailed();
        return await CreateAsync(http, contents, writer, checker, translator["Navigation.MenuCopyTitle", menu.Title].Value,
            ContentStatus.Published, menu.Body, cancellationToken);
    }

    private static async Task<IResult> CreateAsync(HttpContext http, IContentStore contents, ContentJson writer, ICapabilityChecker checker,
        string title, string status, BlockTree body, CancellationToken cancellationToken)
    {
        var result = await contents.SaveAsync(new ContentDraft(NavigationContent.Type)
        {
            Title = title,
            Status = status,
            Body = body,
            AuthorId = http.User.GetUserId(),
            AllowUnfilteredHtml = await checker.HasAsync(http.User, Capabilities.HtmlUnfiltered, cancellationToken),
        }, cancellationToken);
        if (result.Content is not { } created)
            return Problems.Rejected(result.Messages);
        Etags.Write(http, created.Version);
        return Results.Created($"{http.Request.PathBase}/api/v1/content/navigation/{created.Id}", await writer.WriteAsync(created, IncludeSet.None, http, cancellationToken));
    }
}
