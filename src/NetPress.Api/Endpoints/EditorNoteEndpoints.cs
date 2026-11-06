using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Api.Models;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Media;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>编辑器私有批注；读写均按所属内容的编辑权限判定，不借用公开评论权限。</summary>
internal static class EditorNoteEndpoints
{
    internal static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/content/{type}/{contentId:long}/notes");
        group.MapGet("/", ListAsync).WithName("ListEditorNotes");
        group.MapGet("/mentions", MentionsAsync).WithName("ListEditorNoteMentions");
        group.MapGet("/{id:long}", GetAsync).WithName("GetEditorNote");
        group.MapPost("/", CreateAsync).WithName("CreateEditorNote");
        group.MapPut("/{id:long}", UpdateAsync).WithName("UpdateEditorNote");
        group.MapDelete("/{id:long}", DeleteAsync).WithName("DeleteEditorNote");
    }

    private static async ValueTask<IResult?> AuthorizeAsync(HttpContext http, string type, long contentId,
        IContentStore contents, IContentTypeRegistry types, IContentAuthorizer authorizer, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var content = await contents.GetAsync(contentId, cancellationToken);
        if (content is null || content.Type != type || types.Find(type)?.Supports.HasFlag(ContentFeature.EditorNotes) != true)
        {
            return Results.NotFound();
        }

        if (!await authorizer.CanAsync(http.User, ContentOperation.Edit, content, cancellationToken))
        {
            return RequestIdentity.IsAuthenticated(http.User)
                ? CapabilityEndpointExtensions.Forbidden(authorizer.RequiredCapabilities(http.User, ContentOperation.Edit, type, content))
                : CapabilityEndpointExtensions.Unauthenticated();
        }

        return null;
    }

    private static async Task<IResult> ListAsync(HttpContext http, string type, long contentId,
        IContentStore contents, IContentTypeRegistry types, IContentAuthorizer authorizer, IEditorNoteStore notes,
        ApiOptions options, IUserDirectory users, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(http, type, contentId, contents, types, authorizer, cancellationToken) is { } denied)
        {
            return denied;
        }

        var (page, size) = Paging.Read(http, 100, options.MaxPageSize);
        var result = await notes.QueryAsync(contentId, page, size, cancellationToken);
        var authorIds = result.Items.Where(static note => note.UserId.HasValue).Select(static note => note.UserId!.Value).Distinct().ToArray();
        var authors = authorIds.Length == 0 ? new Dictionary<long, User>() : await users.ForIdsAsync(authorIds, cancellationToken);
        var avatars = await AvatarsAsync(http, authors.Values.ToArray(), cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<EditorNoteResponse>(result.Items.Select(note => Map(note, avatars.GetValueOrDefault(note.UserId ?? 0))).ToArray(), result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> CreateAsync(HttpContext http, string type, long contentId, EditorNoteWriteRequest body,
        IContentStore contents, IContentTypeRegistry types, IContentAuthorizer authorizer, IEditorNoteStore notes,
        IUserDirectory users, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(http, type, contentId, contents, types, authorizer, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (http.User.GetUserId() is not { } userId)
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var saved = await notes.SaveAsync(new CommentDraft(contentId)
        {
            Body = body.Body ?? "",
            ParentId = body.ParentId,
            UserId = userId,
            Status = CommentStatus.Pending,
        }, cancellationToken);
        var avatars = await AuthorAvatarsAsync(http, saved, users, cancellationToken);
        return Results.Created($"/api/v1/content/{Uri.EscapeDataString(type)}/{contentId}/notes/{saved.Id}", Map(saved, avatars.GetValueOrDefault(saved.UserId ?? 0)));
    }

    private static async Task<IResult> GetAsync(HttpContext http, string type, long contentId, long id,
        IContentStore contents, IContentTypeRegistry types, IContentAuthorizer authorizer, IEditorNoteStore notes,
        IUserDirectory users, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(http, type, contentId, contents, types, authorizer, cancellationToken) is { } denied)
        {
            return denied;
        }

        var note = await notes.GetAsync(contentId, id, cancellationToken);
        if (note is null)
        {
            return Results.NotFound();
        }
        var avatars = await AuthorAvatarsAsync(http, note, users, cancellationToken);
        return Results.Ok(Map(note, avatars.GetValueOrDefault(note.UserId ?? 0)));
    }

    private static async Task<IResult> UpdateAsync(HttpContext http, string type, long contentId, long id, EditorNoteWriteRequest body,
        IContentStore contents, IContentTypeRegistry types, IContentAuthorizer authorizer, IEditorNoteStore notes,
        IUserDirectory users, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(http, type, contentId, contents, types, authorizer, cancellationToken) is { } denied)
        {
            return denied;
        }

        var existing = await notes.GetAsync(contentId, id, cancellationToken);
        if (existing is null)
        {
            return Results.NotFound();
        }

        if (body.Version is not { } version)
        {
            return Problems.PreconditionFailed();
        }

        if (http.User.GetUserId() is not { } userId)
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        if (existing.Fields.ContainsKey("_wp_note_status"))
        {
            return Problems.BadRequest("EditorNotes.StatusRecordCannotBeEdited");
        }

        var saved = await notes.SaveAsync(existing.ToDraft() with
        {
            Version = version,
            Body = body.Body ?? (body.Status is { } nextStatus && nextStatus != existing.Status ? "" : existing.Body),
            Status = body.Status ?? existing.Status,
            UserId = userId,
        }, cancellationToken);
        var avatars = await AuthorAvatarsAsync(http, saved, users, cancellationToken);
        return Results.Ok(Map(saved, avatars.GetValueOrDefault(saved.UserId ?? 0)));
    }

    private static async Task<IResult> DeleteAsync(HttpContext http, string type, long contentId, long id, int? version,
        IContentStore contents, IContentTypeRegistry types, IContentAuthorizer authorizer, IEditorNoteStore notes,
        CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(http, type, contentId, contents, types, authorizer, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (version is null)
        {
            return Problems.PreconditionFailed();
        }

        return await notes.DeleteAsync(contentId, id, version.Value, cancellationToken) ? Results.NoContent() : Results.NotFound();
    }

    private static EditorNoteResponse Map(Comment note, string? avatar) => new(note.Id, note.ContentId, note.ParentId, note.UserId,
        note.AuthorName, note.Body, note.Status, note.CreatedAt, note.UpdatedAt, note.Version,
        note.Fields.TryGetValue("_wp_note_status", out var action) && action.ValueKind == JsonValueKind.String ? action.GetString() : null, avatar);

    private static async Task<IResult> MentionsAsync(HttpContext http, string type, long contentId,
        IContentStore contents, IContentTypeRegistry types, IContentAuthorizer authorizer, IUserDirectory users,
        CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(http, type, contentId, contents, types, authorizer, cancellationToken) is { } denied)
        {
            return denied;
        }
        var search = http.Request.Query["search"].ToString().Trim();
        if (search.Length > 200)
        {
            return Problems.BadRequest("EditorNotes.InvalidSearch");
        }
        // 只按公开名称搜索，不能用查询反推出账户邮箱；支持 @作者短名。
        var page = await users.QueryAsync(new UserQuery { PublicNameSearch = search.Length == 0 ? null : search, PageSize = 20 }, cancellationToken);
        var avatars = await AvatarsAsync(http, page.Items, cancellationToken);
        return Results.Ok(new PageResponse<EditorNoteUserResponse>(page.Items.Select(user => new EditorNoteUserResponse(user.Id, user.DisplayName,
            user.Slug, avatars.GetValueOrDefault(user.Id))).ToArray(), 1, 20, page.Total));
    }

    private static async Task<IReadOnlyDictionary<long, string>> AuthorAvatarsAsync(HttpContext http, Comment note, IUserDirectory users, CancellationToken cancellationToken)
    {
        var authors = note.UserId is { } id ? await users.ForIdsAsync([id], cancellationToken) : new Dictionary<long, User>();
        return await AvatarsAsync(http, authors.Values.ToArray(), cancellationToken);
    }

    private static async Task<IReadOnlyDictionary<long, string>> AvatarsAsync(HttpContext http, IReadOnlyList<User> users, CancellationToken cancellationToken)
    {
        var ids = users.Where(static user => user.AvatarMediaId.HasValue).Select(static user => user.AvatarMediaId!.Value).Distinct().ToArray();
        var library = http.RequestServices.GetService<IMediaLibrary>();
        var media = library is not null && ids.Length > 0 ? await library.ForIdsAsync(ids, cancellationToken) : new Dictionary<long, MediaItem>();
        return users.ToDictionary(static user => user.Id, user => user.AvatarMediaId is { } id && media.TryGetValue(id, out var image)
            && image.MimeType.StartsWith("image/", StringComparison.Ordinal) ? image.Url : Gravatar(user.Email));
    }

    private static string Gravatar(string email)
    {
        // 与 core/avatar 的 WordPress 规则一致：仅去 PHP 空白并折叠 ASCII，SHA-256 不使用当前文化。
        var value = email.Trim(' ', '\t', '\n', '\r', '\0', '\v');
        var lower = string.Create(value.Length, value, static (span, source) =>
        {
            for (var index = 0; index < source.Length; index++)
            {
                span[index] = source[index] is >= 'A' and <= 'Z' ? (char)(source[index] + ('a' - 'A')) : source[index];
            }
        });
        var hash = email is "" or "0" ? "" : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(lower)));
        return "https://secure.gravatar.com/avatar/" + hash + "?s=64&d=mm&r=g";
    }
}
