using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api.Models;
using NetPress.Menus;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary><c>/api/v1/menus</c>：菜单的读与写（写要 <c>site:settings</c>）；<c>/location/{位置}</c> 给解析好的菜单项。</summary>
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
