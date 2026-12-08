using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;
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
        var group = api.MapGroup("/media").WithTags("媒体");  // i18n: ignore
        group.MapGet("/", ListAsync).WithName("ListMedia").WithSummary("列出媒体：search、mime（前缀，如 image/）、author、attachedTo、unattached、month（yyyyMM，站点时区）、page、pageSize");  // i18n: ignore
        group.MapGet("/months", MonthsAsync).WithName("ListMediaMonths").WithSummary("有上传记录的月份（站点时区），最近的在前");  // i18n: ignore
        group.MapGet("/defaults", DefaultsAsync).WithName("GetMediaDefaults").WithSummary("「附件显示设置」的缺省（对齐 / 链接到 / 尺寸）与可选尺寸；要登录");  // i18n: ignore
        group.MapGet("/{id:long}", GetAsync).WithName("GetMedia");
        group.MapGet("/{id:long}/usages", UsagesAsync).WithName("ListMediaUsages").WithSummary("列出当前用户可编辑的媒体引用：按内容 ID 升序，after 游标、limit（默认 20）");  // i18n: ignore
        group.MapPost("/", UploadAsync).WithName("UploadMedia").WithSummary("上传（multipart/form-data：file、title、alt、caption、description、attachedTo）").RequireCapability(Capabilities.MediaUpload).DisableAntiforgery();  // i18n: ignore
        group.MapPut("/{id:long}/description", UpdateDescriptionAsync).WithName("UpdateMediaDescription");
        group.MapPut("/{id:long}/artwork", UpdateArtworkAsync).WithName("UpdateMediaArtwork");
        group.MapPatch("/{id:long}", UpdateAsync).WithName("UpdateMedia").WithSummary("改标题 / 替代文本 / 说明 / 上传至（attachedTo，0 解开）");  // i18n: ignore
        group.MapPost("/{id:long}/edit", EditAsync).WithName("EditMediaImage").WithSummary("编辑图片：operations（每步 crop / rotate / flip / scale 之一）与 target（all / thumbnail / allButThumbnail）；原件另存，可还原");  // i18n: ignore
        group.MapPost("/{id:long}/edit-copy", CreateEditedCopyAsync).WithName("CreateEditedMediaCopy").WithSummary("将编辑结果保存为新附件").RequireCapability(Capabilities.MediaUpload);  // i18n: ignore
        group.MapPost("/{id:long}/restore", RestoreAsync).WithName("RestoreMediaImage").WithSummary("还原原始图片");  // i18n: ignore
        group.MapDelete("/{id:long}", DeleteAsync).WithName("DeleteMedia");
    }

    private static async Task<IResult> ListAsync(HttpContext http, IMediaLibrary media, IContentStore contents, IContentAuthorizer authorizer, ApiOptions options, IPermalinkRouter router, CancellationToken cancellationToken)
    {
        var q = http.Request.Query;
        var (page, size) = Paging.Read(http, MediaQuery.DefaultPageSize, options.MaxPageSize);
        var month = ContentEndpoints.Value(q["month"]) ?? ContentEndpoints.Value(q["m"]);
        var (year, monthNumber) = month is { Length: 6 } && int.TryParse(month, NumberStyles.None, CultureInfo.InvariantCulture, out var yyyymm) && yyyymm % 100 is >= 1 and <= 12
            ? (yyyymm / 100, yyyymm % 100)
            : ((int?)null, (int?)null);
        var unattached = ContentEndpoints.Value(q["unattached"]) is "1" or "true";
        var mine = ContentEndpoints.Value(q["mine"]) is "1" or "true";
        var authorId = mine ? http.User.GetUserId() : ContentEndpoints.Long(q["author"]);
        if (mine && authorId is null)
            return CapabilityEndpointExtensions.Unauthenticated();
        var mime = q["mime"];
        var result = await media.QueryAsync(new MediaQuery
        {
            Search = ContentEndpoints.Value(q["search"]) ?? ContentEndpoints.Value(q["q"]),
            MimePrefix = mime.Count == 1 ? ContentEndpoints.Value(mime) : null,
            MimePrefixes = mime.Count > 1 ? [.. mime.OfType<string>()] : null,
            AuthorId = authorId,
            AttachedTo = ContentEndpoints.Long(q["attachedTo"]),
            OrderByTitle = q["orderBy"] == "title",
            Ascending = q["order"] == "asc",
            Unattached = unattached,
            EnforceParentVisibility = true,
            Year = year,
            Month = monthNumber,
            Page = page,
            PageSize = size,
        }, cancellationToken);
        if (RequestIdentity.IsAuthenticated(http.User) || result.Items.Any(static item => item.AttachedTo is not null))
        {
            http.Response.Headers.CacheControl = "private, no-store";
        }
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<MediaResponse>([.. result.Items.Select(i => Mappers.ToResponse(i, media, router))], result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> GetAsync(HttpContext http, long id, IMediaLibrary media, IPermalinkRouter router, IContentStore contents, IContentAuthorizer authorizer, ICapabilityChecker capabilities, IUserDirectory users, CancellationToken cancellationToken)
    {
        var item = await media.GetAsync(id, cancellationToken);
        if (item is null)
            return Problems.NotFound("Media.MediaDoesNotExist", id);
        if (!await CanViewAttachmentAsync(http.User, item, new Dictionary<long, Content?>(), contents, authorizer, cancellationToken))
            return Problems.NotFound("Media.MediaDoesNotExist", id);
        if (item.AttachedTo is not null)
            http.Response.Headers.CacheControl = "private, no-store";
        var response = Mappers.ToResponse(item, media, router);
        if (http.Request.Query["editContext"] == "1")
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var canCopy = media is IMediaImageCopies copies && copies.SupportsImageCopy(item.MimeType)
                && await capabilities.HasAsync(http.User, Capabilities.MediaUpload, cancellationToken)
                && await contents.GetAsync(id, cancellationToken) is { } attachment
                && await authorizer.CanAsync(http.User, ContentOperation.Edit, attachment, cancellationToken);
            if (canCopy && item.AttachedTo is long parentId)
            {
                canCopy = await contents.GetAsync(parentId, cancellationToken) is { } parent
                    && await authorizer.CanAsync(http.User, ContentOperation.Edit, parent, cancellationToken);
            }
            response = response with
            {
                CanCreateEditedCopy = canCopy,
                AuthorName = canCopy && item.AuthorId is long authorId ? (await users.GetAsync(authorId, cancellationToken))?.DisplayName : null,
            };
        }
        return Results.Ok(response);
    }

    private static async Task<IResult> UsagesAsync(HttpContext http, long id, IMediaUsageQuery usages, IContentStore contents, IContentAuthorizer authorizer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
            return CapabilityEndpointExtensions.Unauthenticated();
        if (await Authorize(http, id, ContentOperation.Edit, contents, authorizer, translator, cancellationToken) is { } denied)
            return denied;
        var after = ContentEndpoints.Long(http.Request.Query["after"]) ?? 0;
        var limit = int.TryParse(http.Request.Query["limit"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) ? size : 20;
        return Results.Ok(await usages.FindAsync(id, http.User, after, limit, cancellationToken));
    }

    private static async Task<IResult> DefaultsAsync(HttpContext http, ISiteOptions options, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var settings = await options.MediaAsync(cancellationToken);
        // 同 WordPress 的 image_size_names_choose：只列核心三档（full 前端自己补），宽高按「媒体」设置
        MediaSizeResponse[] sizes =
        [
            new(ImageSizes.Thumbnail, translator["Labels.Thumbnail"], settings.ThumbnailWidth, settings.ThumbnailHeight, settings.ThumbnailCrop),
            new(ImageSizes.Medium, translator["Sizes.Medium"], settings.MediumWidth, settings.MediumHeight, false),
            new(ImageSizes.Large, translator["Labels.Large"], settings.LargeWidth, settings.LargeHeight, false),
        ];
        return Results.Ok(new MediaDefaultsResponse(settings.ImageDefaultAlign, settings.ImageDefaultLink, settings.ImageDefaultSize, [.. sizes.Where(static s => s.Width > 0 || s.Height > 0)]));
    }

    private static async Task<IResult> MonthsAsync(IMediaLibrary media, CancellationToken cancellationToken)
    {
        var months = await media.MonthsAsync(cancellationToken);
        return Results.Ok(months.Select(static m => new MediaMonthResponse(m.Year, m.Month, m.Count)).ToArray());
    }

    private static async Task<IResult> UploadAsync(HttpContext http, IFormFile file, [FromForm] string? title, [FromForm] string? alt, [FromForm] string? caption, [FromForm] string? description, [FromForm] long? attachedTo, IMediaLibrary media, IContentStore contents, IContentAuthorizer authorizer, IPermalinkRouter router, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (attachedTo is > 0)
        {
            var parent = await contents.GetAsync(attachedTo.Value, cancellationToken);
            if (parent is null)
                return Problems.Rejected("Media.TheUploadedToContentDoesNotExist", attachedTo.Value);
            if (await AuthorizeContentAsync(http, ContentOperation.Edit, parent, authorizer, cancellationToken) is { } denied)
                return denied;
        }

        LongOperationHeaders.Mark(http.Response);
        await using var stream = file.OpenReadStream();
        var result = await media.UploadAsync(new MediaUpload
        {
            FileName = file.FileName,
            Content = stream,
            ContentType = file.ContentType,
            Title = title,
            Alt = alt,
            Caption = caption,
            Description = description,
            GenerateAudioDescription = http.Request.Form["generateAudioDescription"] == "true",
            AllowUnfilteredHtml = await checker.HasAsync(http.User, Capabilities.HtmlUnfiltered, cancellationToken),
            AuthorId = http.User.GetUserId(),
            AttachedTo = attachedTo is > 0 ? attachedTo : null,
        }, cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        return Results.Created($"/api/v1/media/{result.Item!.Id.ToString(CultureInfo.InvariantCulture)}", Mappers.ToResponse(result.Item, media, router));
    }

    private static async Task<IResult> UpdateDescriptionAsync(HttpContext http, long id, MediaDescriptionRequest body, IContentStore contents, IContentAuthorizer authorizer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var current = await contents.GetAsync(id, cancellationToken);
        if (current is null || current.Type != MediaContentType.Name)
        {
            return Problems.NotFound("Media.MediaDoesNotExist", id);
        }

        if (await AuthorizeContentAsync(http, ContentOperation.Edit, current, authorizer, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (Etags.PreconditionFails(http, current.Version))
        {
            return Problems.PreconditionFailed();
        }

        if (body.Description is null)
        {
            return Results.BadRequest();
        }

        var original = current.ToDraft();
        var draft = MediaContentType.WithDescription(original, body.Description);
        if (ReferenceEquals(original, draft))
        {
            return Results.NoContent();
        }

        var saved = await contents.SaveAsync(draft, cancellationToken);
        return saved.Vetoed ? Problems.Rejected(saved.Messages) : Results.NoContent();
    }

    private static async Task<IResult> UpdateArtworkAsync(HttpContext http, long id, MediaArtworkRequest body, IMediaLibrary media, IContentStore contents, IContentAuthorizer authorizer, CancellationToken cancellationToken)
    {
        var current = await contents.GetAsync(id, cancellationToken);
        if (current is null || current.Type != MediaContentType.Name)
        {
            return Problems.NotFound("Media.MediaDoesNotExist", id);
        }

        if (await AuthorizeContentAsync(http, ContentOperation.Edit, current, authorizer, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (Etags.PreconditionFails(http, current.Version))
        {
            return Problems.PreconditionFailed();
        }

        if (await media.GetAsync(id, cancellationToken) is not { } audio || !audio.MimeType.StartsWith("audio/", StringComparison.Ordinal) ||
            body.MediaId is { } coverId && await media.GetAsync(coverId, cancellationToken) is not { IsImage: true })
        {
            return Problems.Rejected("Mediapicker.FileTypeNotAllowed");
        }

        if (current.FeaturedMediaId == body.MediaId)
        {
            return Results.NoContent();
        }

        var saved = await contents.SaveAsync(current.ToDraft() with { FeaturedMediaId = body.MediaId }, cancellationToken);
        return saved.Vetoed ? Problems.Rejected(saved.Messages) : Results.NoContent();
    }

    private static async Task<IResult> UpdateAsync(HttpContext http, long id, MediaUpdateRequest body, IMediaLibrary media, IContentStore contents, IContentAuthorizer authorizer, IPermalinkRouter router, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (await Authorize(http, id, ContentOperation.Edit, contents, authorizer, translator, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (body.AttachedTo is { } requestedTarget)
        {
            var current = await media.GetAsync(id, cancellationToken);
            if (current?.AttachedTo is { } oldParentId && oldParentId != requestedTarget &&
                await contents.GetAsync(oldParentId, cancellationToken) is { } oldParent &&
                await AuthorizeContentAsync(http, ContentOperation.Edit, oldParent, authorizer, cancellationToken) is { } oldDenied)
            {
                return oldDenied;
            }

            if (requestedTarget > 0)
            {
                var newParent = await contents.GetAsync(requestedTarget, cancellationToken);
                if (newParent is null)
                {
                    return Problems.Rejected("Media.TheUploadedToContentDoesNotExist", requestedTarget);
                }

                if (await AuthorizeContentAsync(http, ContentOperation.Edit, newParent, authorizer, cancellationToken) is { } newDenied)
                {
                    return newDenied;
                }
            }
        }

        var hasDetails = body.Description is not null || body.Artist is not null || body.Album is not null || body.CommentsOpen.HasValue;
        if (hasDetails && media is not IMediaImageCopies)
            return Problems.Rejected("Media.CannotUpdateImageDetails");
        MediaItem item;
        try
        {
            item = hasDetails && media is IMediaImageCopies editor
                ? await editor.UpdateDetailsAsync(id, new ImageCopyMetadata(body.Title, body.Alt, body.Caption, body.Description)
                {
                    Artist = body.Artist,
                    Album = body.Album,
                    CommentsOpen = body.CommentsOpen,
                }, cancellationToken)
                : await media.UpdateAsync(id, body.Title, body.Alt, body.Caption, cancellationToken);
        }
        catch (ContentException ex)
        {
            return Problems.Rejected([ex.Message]);
        }
        if (body.AttachedTo is { } target)
        {
            try
            {
                item = await media.AttachAsync(id, target > 0 ? target : null, cancellationToken);
            }
            catch (ContentNotFoundException)
            {
                return Problems.Rejected("Media.TheUploadedToContentDoesNotExist", target);
            }
            catch (ContentException ex)
            {
                return Problems.Rejected([ex.Message]);
            }
        }

        return Results.Ok(Mappers.ToResponse(item, media, router));
    }

    private static async Task<IResult> EditAsync(HttpContext http, long id, MediaEditRequest body, IMediaLibrary media, IContentStore contents, IContentAuthorizer authorizer, IPermalinkRouter router, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (await Authorize(http, id, ContentOperation.Edit, contents, authorizer, translator, cancellationToken) is { } denied)
        {
            return denied;
        }

        var target = body.Target?.Trim().ToLowerInvariant() switch
        {
            null or "" or "all" => ImageEditTarget.All,
            "thumbnail" => ImageEditTarget.Thumbnail,
            "allbutthumbnail" or "nothumb" => ImageEditTarget.AllButThumbnail,
            _ => (ImageEditTarget?)null,
        };
        if (target is null)
        {
            return Problems.Rejected("Media.TargetMustBeAllThumbnailOrAllButThumbnail");
        }

        var operations = ParseOperations(body.Operations, allowStraightening: false);
        if (operations is null)
            return Problems.Rejected("Media.FlipMustBeHorizontalOrVertical");
        LongOperationHeaders.Mark(http.Response);
        try
        {
            return Results.Ok(Mappers.ToResponse(await media.EditImageAsync(id, new ImageEdit(operations, target.Value), cancellationToken), media, router));
        }
        catch (ContentException ex)
        {
            return Problems.Rejected([ex.Message]);
        }
    }

    private static List<ImageOperation>? ParseOperations(List<MediaEditStep> steps, bool allowStraightening)
    {
        var operations = new List<ImageOperation>(steps.Count);
        foreach (var step in steps)
        {
            var flip = step.Flip?.Trim().ToLowerInvariant() switch
            {
                null or "" => (ImageFlip?)null,
                "horizontal" or "h" => ImageFlip.Horizontal,
                "vertical" or "v" => ImageFlip.Vertical,
                _ => (ImageFlip?)null,
            };
            if (step.Flip is { Length: > 0 } && flip is null)
            {
                return null;
            }

            operations.Add(new ImageOperation
            {
                Crop = step.Crop is { } crop ? new ImageCrop(crop.X, crop.Y, crop.Width, crop.Height) : null,
                Rotate = step.Rotate,
                RotationDegrees = allowStraightening ? step.RotationDegrees : null,
                Flip = flip,
                Scale = step.Scale is { } scale ? new ImageScale(scale.Width, scale.Height) : null,
            });
        }
        return operations;
    }

    private static async Task<IResult> CreateEditedCopyAsync(HttpContext http, long id, MediaImageCopyRequest body, IMediaLibrary media, IContentStore contents, IContentAuthorizer authorizer, IPermalinkRouter router, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (await Authorize(http, id, ContentOperation.Edit, contents, authorizer, translator, cancellationToken) is { } denied)
            return denied;
        if (await media.GetAsync(id, cancellationToken) is not { } item)
            return Problems.NotFound("Media.MediaDoesNotExist", id);
        if (item.Url != body.SourceUrl || media is not IMediaImageCopies copies || !copies.SupportsImageCopy(item.MimeType))
            return Problems.Rejected("Media.CannotCreateImageCopy");
        if (item.AttachedTo is long parentId)
        {
            if (await contents.GetAsync(parentId, cancellationToken) is not { } parent)
                return Problems.Rejected("Media.TheUploadedToContentDoesNotExist", parentId);
            if (await AuthorizeContentAsync(http, ContentOperation.Edit, parent, authorizer, cancellationToken) is { } parentDenied)
                return parentDenied;
        }
        var operations = ParseOperations(body.Operations, allowStraightening: true);
        if (operations is null)
            return Problems.Rejected("Media.FlipMustBeHorizontalOrVertical");
        LongOperationHeaders.Mark(http.Response);
        try
        {
            var result = await copies.CreateEditedCopyAsync(item, operations, new ImageCopyMetadata(body.Title, body.Alt, body.Caption, body.Description), http.User.GetUserId(), cancellationToken);
            if (result.Vetoed)
                return Problems.Rejected(result.Messages);
            return Results.Created($"/api/v1/media/{result.Item!.Id.ToString(CultureInfo.InvariantCulture)}", Mappers.ToResponse(result.Item, media, router));
        }
        catch (ContentException ex)
        {
            return Problems.Rejected([ex.Message]);
        }
    }

    private static async Task<IResult> RestoreAsync(HttpContext http, long id, IMediaLibrary media, IContentStore contents, IContentAuthorizer authorizer, IPermalinkRouter router, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (await Authorize(http, id, ContentOperation.Edit, contents, authorizer, translator, cancellationToken) is { } denied)
        {
            return denied;
        }

        var current = await media.GetAsync(id, cancellationToken);
        if (current is { OriginalPath: null })
        {
            LongOperationHeaders.MarkNormal(http.Response);
            return Results.Ok(Mappers.ToResponse(current, media, router));
        }

        if (current is not null)
        {
            LongOperationHeaders.Mark(http.Response);
        }

        try
        {
            return Results.Ok(Mappers.ToResponse(await media.RestoreOriginalAsync(id, cancellationToken), media, router));
        }
        catch (ContentException ex)
        {
            return Problems.Rejected([ex.Message]);
        }
    }

    private static async Task<IResult> DeleteAsync(HttpContext http, long id, IMediaLibrary media, IContentStore contents, IContentAuthorizer authorizer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (await Authorize(http, id, ContentOperation.Delete, contents, authorizer, translator, cancellationToken) is { } denied)
        {
            return denied;
        }

        await media.DeleteAsync(id, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult?> Authorize(HttpContext http, long id, ContentOperation operation, IContentStore contents, IContentAuthorizer authorizer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var content = await contents.GetAsync(id, cancellationToken);
        if (content is null || content.Type != MediaContentType.Name)
        {
            return Problems.NotFound("Media.MediaDoesNotExist", id);
        }

        return await AuthorizeContentAsync(http, operation, content, authorizer, cancellationToken);
    }

    private static async Task<IResult?> AuthorizeContentAsync(HttpContext http, ContentOperation operation, Content content, IContentAuthorizer authorizer, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        return await authorizer.CanAsync(http.User, operation, content, cancellationToken) ? null : CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(http.User, operation, content.Type, content));
    }

    private static Task<bool> CanViewAttachmentAsync(
        System.Security.Claims.ClaimsPrincipal user,
        MediaItem item,
        Dictionary<long, Content?> parentCache,
        IContentStore contents,
        IContentAuthorizer authorizer,
        CancellationToken cancellationToken) =>
        CanViewAttachmentAsync(user, item.AttachedTo, parentCache, contents, authorizer, cancellationToken);

    internal static async Task<bool> CanViewAttachmentAsync(
        System.Security.Claims.ClaimsPrincipal user,
        long? parentId,
        Dictionary<long, Content?> parentCache,
        IContentStore contents,
        IContentAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        if (parentId is not { } targetId)
        {
            return true;
        }

        if (!parentCache.TryGetValue(targetId, out var parent))
        {
            parent = await contents.GetAsync(targetId, cancellationToken);
            parentCache[targetId] = parent;
        }

        if (parent is null || (parent.Status == ContentStatus.Published && !parent.IsProtected))
        {
            return true;
        }

        return RequestIdentity.IsAuthenticated(user) && await authorizer.CanAsync(user, ContentOperation.Edit, parent, cancellationToken);
    }
}
