using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>站点编辑器的字体库与公开字形资源。</summary>
internal static class ThemeFontEndpoints
{
    internal const string LibraryPath = "/api/v1/admin/theme-fonts";

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(LibraryPath, ListAsync).ExcludeFromDescription();
        endpoints.MapPost(LibraryPath, WriteAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapMethods("/_np/theme-fonts/{id:guid}", [HttpMethods.Get, HttpMethods.Head], ReadAsync).ExcludeFromDescription();
    }

    private static async Task<IResult> ListAsync(HttpContext http, ICapabilityChecker checker, ThemeFontLibrary library, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await DenialAsync(http, checker, ct) is { } denied)
            return denied;
        var faces = await library.ListAsync(ct);
        return Results.Json(faces.Select(ThemeFontLibrary.Option).ToArray(), ThemeFontJsonContext.Default.ThemeFontOptionArray);
    }

    private static async Task<IResult> WriteAsync(HttpContext http, AdminContext admin, ICapabilityChecker checker, IAntiforgery antiforgery,
        ThemeFontLibrary library, ThemeSettingsService settings, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await DenialAsync(http, checker, ct) is { } denied)
            return denied;
        if (!http.Request.HasFormContentType)
            return Results.BadRequest();
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            size.MaxRequestBodySize = ThemeFontMetadata.MaxFileSize + 64 * 1024;

        IFormCollection form;
        try
        {
            await antiforgery.ValidateRequestAsync(http);
            form = await http.Request.ReadFormAsync(ct);
        }
        catch (Exception error) when (error is AntiforgeryValidationException or InvalidDataException or BadHttpRequestException)
        {
            return Results.BadRequest();
        }

        if (form["action"] == "update")
        {
            if (admin.Descriptor.Theme is not { Length: > 0 } theme || form["theme"] != theme ||
                !int.TryParse(form["designVersion"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var version))
            {
                return Results.BadRequest();
            }
            ThemeFontActivation? activation;
            try
            {
                activation = JsonSerializer.Deserialize(form["activation"].ToString(), ThemeFontJsonContext.Default.ThemeFontActivation);
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }
            if (activation is null)
                return Results.BadRequest();
            LongOperationHeaders.MarkNormal(http.Response);
            var outcome = await settings.ActivateFontsAsync(theme, version, activation, library, ct);
            return outcome.Result is { } updated ? Results.Json(updated, ThemeFontJsonContext.Default.ThemeFontActivationResult) :
                outcome.Stale ? Results.Conflict() : Results.UnprocessableEntity();
        }

        if (form["action"] == "delete")
        {
            var slug = form["slug"].ToString();
            var id = form["id"].ToString();
            if (slug.Length != 32 || !slug.StartsWith("np-font-", StringComparison.Ordinal) || !slug[8..].All(char.IsAsciiHexDigitLower) ||
                id.Length > 0 && !Guid.TryParse(id, out _))
            {
                return Results.BadRequest();
            }
            LongOperationHeaders.MarkNormal(http.Response);
            return await library.DeleteAsync(slug, id.Length > 0 ? Guid.Parse(id) : null, ct)
                ? Results.NoContent() : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        if (form["action"] != "upload" || form.Files.Count != 1 ||
            form.Files.GetFile("font") is not { Length: >= 12 and <= ThemeFontMetadata.MaxFileSize } file)
        {
            return Results.BadRequest();
        }

        LongOperationHeaders.Mark(http.Response);
        var data = new byte[(int)file.Length];
        await using var stream = file.OpenReadStream();
        await stream.ReadExactlyAsync(data, ct);
        var metadata = ThemeFontMetadata.Read(data, Path.GetExtension(file.FileName));
        if (metadata is null)
            return Results.UnprocessableEntity();
        var item = await library.UploadAsync(data, metadata, ct);
        return item is null ? Results.StatusCode(StatusCodes.Status409Conflict) :
            Results.Json(ThemeFontLibrary.Option(item), ThemeFontJsonContext.Default.ThemeFontOption);
    }

    private static async Task<IResult> ReadAsync(Guid id, HttpContext http, ThemeFontLibrary library, CancellationToken ct)
    {
        if (await library.OpenAsync(id, ct) is not { } file)
            return Results.NotFound();
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.Stream(file.Stream, file.ContentType);
    }

    private static async Task<IResult?> DenialAsync(HttpContext http, ICapabilityChecker checker, CancellationToken ct)
    {
        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();
        return await checker.HasAsync(http.User, Capabilities.SiteThemes, ct) ? null : Results.StatusCode(StatusCodes.Status403Forbidden);
    }
}
