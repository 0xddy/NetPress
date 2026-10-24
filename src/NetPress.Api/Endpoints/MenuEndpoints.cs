using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api.Models;
using NetPress.Kernel.Shells;
using NetPress.Menus;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/menus</c>：菜单的读与写（写要 <c>site:settings</c>）；<c>/location/{位置}</c> 给解析好的菜单项，
/// <c>/locations</c> 给当前主题声明的位置与各自挂着的菜单（后台菜单页的「显示位置」用它）。
/// </summary>
public static class MenuEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/menus").WithTags("菜单");
        group.MapGet("/", ListAsync).WithName("ListMenus");
        group.MapGet("/{id:long}", GetAsync).WithName("GetMenu");
        group.MapGet("/location/{location}", LocationAsync).WithName("MenuAtLocation").WithSummary("某个位置解析好的菜单项（未发布内容的项不出现）");
        group.MapGet("/locations", ListLocationsAsync).WithName("ListMenuLocations").WithSummary("当前主题声明的菜单位置与各自挂着的菜单；换主题后仍被占用的旧位置也列出（declared=false）").RequireCapability(Capabilities.SiteSettings);
        group.MapPost("/", CreateAsync).WithName("CreateMenu").RequireCapability(Capabilities.SiteSettings);
        group.MapPut("/{id:long}", UpdateAsync).WithName("UpdateMenu").RequireCapability(Capabilities.SiteSettings);
        group.MapDelete("/{id:long}", DeleteAsync).WithName("DeleteMenu").RequireCapability(Capabilities.SiteSettings);
    }

    private static async Task<IResult> ListAsync(IMenuStore menus, CancellationToken cancellationToken) =>
        Results.Ok((await menus.AllAsync(cancellationToken)).Select(Mappers.ToResponse).ToArray());

    private static async Task<IResult> GetAsync(HttpContext http, long id, IMenuStore menus, CancellationToken cancellationToken)
    {
        var menu = await menus.GetAsync(id, cancellationToken);
        if (menu is null)
        {
            return Problems.NotFound($"菜单 {id} 不存在");
        }

        Etags.Write(http, menu.Version);
        return Results.Ok(Mappers.ToResponse(menu));
    }

    private static async Task<IResult> LocationAsync(string location, IMenuStore menus, CancellationToken cancellationToken) =>
        Results.Ok((await menus.ResolveAsync(location, cancellationToken)).Select(Mappers.ToResponse).ToArray());

    /// <summary>位置清单：先按主题清单的顺序给声明过的，再给没声明但还被占着的（按位置名排）。</summary>
    private static async Task<IResult> ListLocationsAsync(IMenuStore menus, IThemeCatalog themes, ShellBuildContext context, CancellationToken cancellationToken)
    {
        var declared = context.Descriptor.Theme is { } theme && themes.Find(theme) is { } manifest
            ? manifest.Menus
            : new Dictionary<string, string>(StringComparer.Ordinal);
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

        return Results.Ok(result.ToArray());

        MenuLocationResponse Describe(string key, string label, bool declared) =>
            taken.TryGetValue(key, out var menu)
                ? new MenuLocationResponse(key, label, declared, menu.Id, menu.Name)
                : new MenuLocationResponse(key, label, declared, null, null);
    }

    private static async Task<IResult> CreateAsync(MenuWriteRequest body, IMenuStore menus, CancellationToken cancellationToken)
    {
        var result = await menus.SaveAsync(Mappers.Apply(new MenuDraft(), body), cancellationToken);
        return result.Vetoed ? Problems.Rejected(result.Messages) : Results.Created($"/api/v1/menus/{result.Menu!.Id.ToString(CultureInfo.InvariantCulture)}", Mappers.ToResponse(result.Menu));
    }

    private static async Task<IResult> UpdateAsync(HttpContext http, long id, MenuWriteRequest body, IMenuStore menus, CancellationToken cancellationToken)
    {
        var existing = await menus.GetAsync(id, cancellationToken);
        if (existing is null)
        {
            return Problems.NotFound($"菜单 {id} 不存在");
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

    private static async Task<IResult> DeleteAsync(long id, IMenuStore menus, CancellationToken cancellationToken) =>
        await menus.DeleteAsync(id, cancellationToken) ? Results.NoContent() : Problems.NotFound($"菜单 {id} 不存在");
}
