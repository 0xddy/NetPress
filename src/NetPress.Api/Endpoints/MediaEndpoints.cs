using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using NetPress.Api.Models;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary><c>/api/v1/media</c>：上传（multipart）、列表、元数据。上传要 <c>media:upload</c>；改与删按媒体内容的资源授权。</summary>
public static class MediaEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/media").WithTags("媒体");
        group.MapGet("/", ListAsync).WithName("ListMedia").WithSummary("列出媒体：search、mime（前缀，如 image/）、author、page、pageSize");
        group.MapGet("/{id:long}", GetAsync).WithName("GetMedia");
        group.MapPost("/", UploadAsync).WithName("UploadMedia").WithSummary("上传（multipart/form-data：file、title、alt、caption）").RequireCapability(Capabilities.MediaUpload).DisableAntiforgery();
        group.MapPatch("/{id:long}", UpdateAsync).WithName("UpdateMedia");
        group.MapDelete("/{id:long}", DeleteAsync).WithName("DeleteMedia");
    }

    private static async Task<IResult> ListAsync(HttpContext http, IMediaLibrary media, ApiOptions options, CancellationToken cancellationToken)
    {
        var q = http.Request.Query;
        var (page, size) = Paging.Read(http, MediaQuery.DefaultPageSize, options.MaxPageSize);
        var result = await media.QueryAsync(new MediaQuery
        {
            Search = ContentEndpoints.Value(q["search"]) ?? ContentEndpoints.Value(q["q"]),
            MimePrefix = ContentEndpoints.Value(q["mime"]),
            AuthorId = ContentEndpoints.Long(q["author"]),
            Page = page,
            PageSize = size,
        }, cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<MediaResponse>([.. result.Items.Select(Mappers.ToResponse)], result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> GetAsync(long id, IMediaLibrary media, CancellationToken cancellationToken)
    {
        var item = await media.GetAsync(id, cancellationToken);
        return item is null ? Problems.NotFound($"媒体 {id} 不存在") : Results.Ok(Mappers.ToResponse(item));
    }

    private static async Task<IResult> UploadAsync(HttpContext http, IFormFile file, [FromForm] string? title, [FromForm] string? alt, [FromForm] string? caption, IMediaLibrary media, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        await using var stream = file.OpenReadStream();
        var result = await media.UploadAsync(new MediaUpload
        {
            FileName = file.FileName,
            Content = stream,
            ContentType = file.ContentType,
            Title = title,
            Alt = alt,
            Caption = caption,
            AuthorId = http.User.GetUserId(),
        }, cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        return Results.Created($"/api/v1/media/{result.Item!.Id.ToString(CultureInfo.InvariantCulture)}", Mappers.ToResponse(result.Item));
    }

    private static async Task<IResult> UpdateAsync(HttpContext http, long id, MediaUpdateRequest body, IMediaLibrary media, IContentStore contents, IContentAuthorizer authorizer, CancellationToken cancellationToken)
    {
        if (await Authorize(http, id, ContentOperation.Edit, contents, authorizer, cancellationToken) is { } denied)
        {
            return denied;
        }

        var item = await media.UpdateAsync(id, body.Title, body.Alt, body.Caption, cancellationToken);
        return Results.Ok(Mappers.ToResponse(item));
    }

    private static async Task<IResult> DeleteAsync(HttpContext http, long id, IMediaLibrary media, IContentStore contents, IContentAuthorizer authorizer, CancellationToken cancellationToken)
    {
        if (await Authorize(http, id, ContentOperation.Delete, contents, authorizer, cancellationToken) is { } denied)
        {
            return denied;
        }

        await media.DeleteAsync(id, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult?> Authorize(HttpContext http, long id, ContentOperation operation, IContentStore contents, IContentAuthorizer authorizer, CancellationToken cancellationToken)
    {
        var content = await contents.GetAsync(id, cancellationToken);
        if (content is null || content.Type != MediaContentType.Name)
        {
            return Problems.NotFound($"媒体 {id} 不存在");
        }

        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        return await authorizer.CanAsync(http.User, operation, content, cancellationToken) ? null : CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(http.User, operation, content.Type, content));
    }
}
