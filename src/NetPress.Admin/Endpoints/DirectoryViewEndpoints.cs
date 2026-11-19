using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>保存当前账号的站点编辑器目录视图。</summary>
internal static class DirectoryViewEndpoints
{
    internal static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/admin/_actions/site-directory-view", SaveAsync).DisableAntiforgery().ExcludeFromDescription();

    private static async Task<IResult> SaveAsync(HttpContext http, AdminContext admin, IAntiforgery antiforgery,
        DirectoryViewPreferences preferences, CancellationToken cancellationToken)
    {
        if (admin.UserId is null)
            return Results.Unauthorized();
        if (!await admin.HasAsync(Capabilities.SiteThemes, cancellationToken))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!http.Request.HasFormContentType)
            return Results.BadRequest();
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest();
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var directory = form["directory"].ToString();
        if (!DirectoryViewPreferences.Supports(directory))
            return Results.BadRequest();
        if (directory == DirectoryViewPreferences.Pages &&
            !await admin.HasAsync(Capabilities.Content("page", Capabilities.Edit), cancellationToken) &&
            !await admin.HasAsync(Capabilities.Content("page", Capabilities.EditOthers), cancellationToken))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
        return await preferences.SaveAsync(directory, form, cancellationToken) ? Results.NoContent() : Results.BadRequest();
    }
}
