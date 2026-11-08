using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Menus;
using NetPress.Plugins;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>管理工作区首次打开时，显式准备共享导航菜单。</summary>
internal static class NavigationManagerEndpoints
{
    internal const string FallbackPath = "/api/v1/admin/navigation-manager/fallback";

    internal static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost(FallbackPath, EnsureFallbackAsync).DisableAntiforgery().ExcludeFromDescription();

    private static async Task<IResult> EnsureFallbackAsync(HttpContext http, AdminContext admin, IAntiforgery antiforgery,
        ICapabilityChecker checker, IContentTypeRegistry types, IContentStatusRegistry statuses, IContentStore contents, IMenuStore menus, ITermStore terms,
        IPermalinkRouter router, IDistributedLock writeLock, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();
        if (!await checker.HasAsync(http.User, Capabilities.SiteThemes, cancellationToken))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest();
        }
        if (types.Find(NavigationContent.Type) is null)
            return Results.NotFound();

        // 两个页面同时发现目录为空时，只允许一个请求创建缺省菜单。
        await using var lease = await writeLock.AcquireAsync("netpress.admin.navigation-fallback", cancellationToken);
        var existing = await contents.QueryAsync(new ContentQuery
        {
            Types = [NavigationContent.Type],
            Statuses = [.. statuses.All.Where(static status => status.Name != ContentStatus.Trashed).Select(static status => status.Name)],
            PageSize = 1,
            NoCache = true,
        }, cancellationToken);
        if (existing.Items.Count > 0)
            return Results.NoContent();

        var classic = await menus.ForLocationAsync("primary", cancellationToken)
            ?? await menus.FindAsync("primary", cancellationToken)
            ?? (await menus.AllAsync(cancellationToken)).MaxBy(static menu => menu.Id);
        var items = classic is null ? [] : await classic.ResolveItemsAsync(contents, terms, router, cancellationToken);
        var useClassic = classic is not null && items.Count > 0;
        var result = await contents.SaveAsync(new ContentDraft(NavigationContent.Type)
        {
            Title = useClassic ? classic!.Name : translator["CommandPalette.Navigation"].Value,
            Slug = useClassic ? classic!.Slug : "navigation",
            Status = ContentStatus.Published,
            AuthorId = admin.UserId,
            Body = useClassic ? NavigationContent.FromClassicMenu(items) : new BlockTree
            {
                Blocks = [new Block { Id = "navigation-fallback-pages", Type = "core/page-list" }],
            },
        }, cancellationToken);
        return result.Content is null ? Results.UnprocessableEntity() : Results.NoContent();
    }
}
