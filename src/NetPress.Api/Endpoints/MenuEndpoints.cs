using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Contents;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Menus;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/menus</c>：菜单的读与写（写要 <c>site:settings</c>）；<c>/location/{位置}</c> 给解析好的菜单项，
/// <c>/locations</c> 给当前主题（连同父主题链，同前台）声明的位置与各自挂着的菜单，<c>PUT /locations</c> 按位置改挂（「管理位置」）。
/// </summary>
public static class MenuEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/menus").WithTags("菜单");  // i18n: ignore
        group.MapGet("/", ListAsync).WithName("ListMenus");
        group.MapGet("/{id:long}", GetAsync).WithName("GetMenu");
        group.MapGet("/location/{location}", LocationAsync).WithName("MenuAtLocation").WithSummary("某个位置解析好的菜单项（未发布内容的项不出现）");  // i18n: ignore
        group.MapGet("/locations", ListLocationsAsync).WithName("ListMenuLocations").WithSummary("当前主题（连同父主题链）声明的菜单位置与各自挂着的菜单；换主题后仍被占用的旧位置也列出（declared=false）").RequireCapability(Capabilities.SiteSettings);  // i18n: ignore
        group.MapPut("/locations", AssignLocationsAsync).WithName("AssignMenuLocations").WithSummary("按位置改挂菜单（「管理位置」）：请求体 {\"primary\": 3, \"footer\": null}，只改给了的位置，null 或 0 摘下；返回与 GET 同形").RequireCapability(Capabilities.SiteSettings);  // i18n: ignore
        group.MapPost("/", CreateAsync).WithName("CreateMenu").RequireCapability(Capabilities.SiteSettings);
        group.MapPut("/{id:long}", UpdateAsync).WithName("UpdateMenu").RequireCapability(Capabilities.SiteSettings);
        group.MapDelete("/{id:long}", DeleteAsync).WithName("DeleteMenu").RequireCapability(Capabilities.SiteSettings);
    }

    private static async Task<IResult> ListAsync(HttpContext http, IMenuStore menus, IContentStore contents, ICapabilityChecker checker, CancellationToken cancellationToken)
    {
        var all = await menus.AllAsync(cancellationToken);
        if (await checker.HasAsync(http.User, Capabilities.SiteSettings, cancellationToken))
        {
            return Results.Ok(all.Select(Mappers.ToResponse).ToArray());
        }

        var visibility = new Dictionary<long, bool>();
        var filtered = new MenuResponse[all.Count];
        for (var i = 0; i < all.Count; i++)
        {
            filtered[i] = Mappers.ToResponse(await FilterVisibleItemsAsync(all[i], contents, visibility, cancellationToken));
        }

        return Results.Ok(filtered);
    }

    private static async Task<IResult> GetAsync(HttpContext http, long id, IMenuStore menus, IContentStore contents, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var menu = await menus.GetAsync(id, cancellationToken);
        if (menu is null)
        {
            return Problems.NotFound("Menu.MenuDoesNotExist", id);
        }

        if (!await checker.HasAsync(http.User, Capabilities.SiteSettings, cancellationToken))
        {
            menu = await FilterVisibleItemsAsync(menu, contents, new Dictionary<long, bool>(), cancellationToken);
        }

        Etags.Write(http, menu.Version);
        return Results.Ok(Mappers.ToResponse(menu));
    }

    private static async Task<Menu> FilterVisibleItemsAsync(Menu menu, IContentStore contents, Dictionary<long, bool> visibility, CancellationToken cancellationToken)
    {
        if (menu.Items.Count == 0)
        {
            return menu;
        }

        var removed = new HashSet<long>();
        foreach (var item in menu.Items)
        {
            if (item.Kind != MenuItemKinds.Content)
            {
                continue;
            }

            if (item.TargetId is not { } targetId)
            {
                removed.Add(item.Id);
                continue;
            }

            if (!visibility.TryGetValue(targetId, out var isPublished))
            {
                var content = await contents.GetAsync(targetId, cancellationToken);
                isPublished = content is not null && content.Status == ContentStatus.Published;
                visibility[targetId] = isPublished;
            }

            if (!isPublished)
            {
                removed.Add(item.Id);
            }
        }

        if (removed.Count == 0)
        {
            return menu;
        }

        // 子项若挂在已隐藏内容下面，也一并递归隐藏
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var item in menu.Items)
            {
                if (item.ParentId is { } parentId && removed.Contains(parentId) && removed.Add(item.Id))
                {
                    changed = true;
                }
            }
        }

        return menu with { Items = [.. menu.Items.Where(item => !removed.Contains(item.Id))] };
    }

    private static async Task<IResult> LocationAsync(string location, IMenuStore menus, CancellationToken cancellationToken) =>
        Results.Ok((await menus.ResolveAsync(location, cancellationToken)).Select(Mappers.ToResponse).ToArray());

    private static async Task<IResult> ListLocationsAsync(IMenuStore menus, IThemeCatalog themes, ShellBuildContext context, CancellationToken cancellationToken) =>
        Results.Ok(await DescribeLocationsAsync(menus, themes, context, cancellationToken));

    /// <summary>「管理位置」：合并语义改挂菜单（WordPress 把提交的 <c>menu-locations</c> array_merge 进已有的指派）。</summary>
    private static async Task<IResult> AssignLocationsAsync(Dictionary<string, long?> body, IMenuStore menus, IThemeCatalog themes, ShellBuildContext context, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var assignments = new Dictionary<string, long?>(StringComparer.Ordinal);
        foreach (var (location, menuId) in body ?? [])
        {
            if (!ContentTypeNames.IsValidSegment(location))
            {
                errors.Add(translator["Menu.LocationNameIsInvalidItMustStartWithALowercase", location]);
                continue;
            }

            // 0 与 null 都是摘下（同 WordPress 的「— 选择菜单 —」value=0）
            assignments[location] = menuId is > 0 ? menuId : null;
        }

        var existing = (await menus.AllAsync(cancellationToken)).Select(static m => m.Id).ToHashSet();
        foreach (var missing in assignments.Values.OfType<long>().Distinct().Where(id => !existing.Contains(id)))
        {
            errors.Add(translator["Menu.MenuDoesNotExist", missing.ToString(CultureInfo.InvariantCulture)]);
        }

        if (errors.Count > 0)
        {
            return Problems.Rejected(errors);
        }

        try
        {
            await menus.AssignLocationsAsync(assignments, cancellationToken);
        }
        catch (ContentNotFoundException exception)
        {
            // 校验之后才被删掉的菜单
            return Problems.Rejected([exception.Message]);
        }

        return Results.Ok(await DescribeLocationsAsync(menus, themes, context, cancellationToken));
    }

    /// <summary>位置清单：先按主题链合并后的顺序给声明过的（父主题的在前，同前台），再给没声明但还被占着的（按位置名排）。</summary>
    private static async Task<MenuLocationResponse[]> DescribeLocationsAsync(IMenuStore menus, IThemeCatalog themes, ShellBuildContext context, CancellationToken cancellationToken)
    {
        var declared = ThemeChains.MenuLocations(themes, context.Descriptor.Theme);
        var taken = new Dictionary<string, Menu>(StringComparer.Ordinal);
        foreach (var menu in await menus.AllAsync(cancellationToken))
        {
            foreach (var location in menu.Locations)
            {
                taken.TryAdd(location, menu);
            }
        }

        var result = new List<MenuLocationResponse>();
        foreach (var (key, label) in declared)
        {
            result.Add(Describe(key, string.IsNullOrWhiteSpace(label) ? key : label, declared: true));
        }

        foreach (var key in taken.Keys.Where(k => !declared.ContainsKey(k)).OrderBy(static k => k, StringComparer.Ordinal))
        {
            result.Add(Describe(key, key, declared: false));
        }

        return [.. result];

        MenuLocationResponse Describe(string key, string label, bool declared) =>
            taken.TryGetValue(key, out var menu)
                ? new MenuLocationResponse(key, label, declared, menu.Id, menu.Name)
                : new MenuLocationResponse(key, label, declared, null, null);
    }

    private static async Task<IResult> CreateAsync(MenuWriteRequest body, IMenuStore menus, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var result = await menus.SaveAsync(Mappers.Apply(new MenuDraft(), body), cancellationToken);
        return result.Vetoed ? Problems.Rejected(result.Messages) : Results.Created($"/api/v1/menus/{result.Menu!.Id.ToString(CultureInfo.InvariantCulture)}", Mappers.ToResponse(result.Menu));
    }

    private static async Task<IResult> UpdateAsync(HttpContext http, long id, MenuWriteRequest body, IMenuStore menus, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var existing = await menus.GetAsync(id, cancellationToken);
        if (existing is null)
        {
            return Problems.NotFound("Menu.MenuDoesNotExist", id);
        }

        if (Etags.PreconditionFails(http, existing.Version))
        {
            return Problems.PreconditionFailed();
        }

        var result = await menus.SaveAsync(Mappers.Apply(existing.ToDraft(), body) with { Version = body.Version ?? existing.Version }, cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        Etags.Write(http, result.Menu!.Version);
        return Results.Ok(Mappers.ToResponse(result.Menu));
    }

    private static async Task<IResult> DeleteAsync(long id, IMenuStore menus, IStringLocalizer translator, CancellationToken cancellationToken) =>
        await menus.DeleteAsync(id, cancellationToken) ? Results.NoContent() : Problems.NotFound("Menu.MenuDoesNotExist", id);
}
