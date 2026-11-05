using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Kernel.Http;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/comments</c>（评论模块启用时才有）：列表、读、发（JSON 或浏览器表单）、审核、删除；<c>/api/v1/content/{type}/{id}/comments</c> 是已通过的评论树。
/// 发评论不用登录（访客要名字与邮箱）；看非公开状态、改状态、删除要 <c>comments:moderate</c>。
/// </summary>
public static class CommentEndpoints
{
    /// <summary>浏览器表单端点。</summary>
    public const string FormPath = "/api/v1/comments/form";

    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/comments").WithTags("评论");  // i18n: ignore
        group.MapGet("/", ListAsync).WithName("ListComments").WithSummary(
            "列出评论：contentId、status（逗号分隔，缺省 approved；非 approved 要 comments:moderate）、parent、search（作者名、网址、正文；审核者另含邮箱/IP）、"  // i18n: ignore
            + "order（newest 为最新的在前，缺省最早的在前）、page、pageSize；公开列表只含公开类型已发布且无密码的内容，指定 contentId 可使用已解锁的密码内容；有 comments:moderate 的调用方另得 authorEmail / authorIp / authorUserAgent");  // i18n: ignore
        group.MapGet("/{id:long}", GetAsync).WithName("GetComment");
        group.MapPost("/", CreateAsync).WithName("CreateComment").WithSummary("发评论（JSON）");  // i18n: ignore
        group.MapPost("/form", CreateFromFormAsync).WithName("CreateCommentForm").WithSummary("发评论（浏览器表单，带防伪字段，成功后跳回内容页）").DisableAntiforgery();  // i18n: ignore
        group.MapPatch("/{id:long}/status", SetStatusAsync).WithName("SetCommentStatus").RequireCapability(Capabilities.CommentsModerate);
        group.MapDelete("/{id:long}", DeleteAsync).WithName("DeleteComment").RequireCapability(Capabilities.CommentsModerate);
        api.MapGet("/content/{type}/{id:long}/comments", TreeAsync).WithTags("评论").WithName("ContentComments").WithSummary("某条内容的评论树（已通过的）");  // i18n: ignore
    }

    private static async Task<IResult> ListAsync(HttpContext http, ICommentStore comments, IContentStore contents, IContentTypeRegistry types, ICapabilityChecker checker, ApiOptions options, CancellationToken cancellationToken)
    {
        var q = http.Request.Query;
        var (page, size) = Paging.Read(http, CommentQuery.DefaultPageSize, options.MaxPageSize);
        var statuses = ContentEndpoints.Split(q["status"]);
        if (statuses.Count == 0)
        {
            statuses = [CommentStatus.Approved];
        }

        var moderator = await checker.HasAsync(http.User, Capabilities.CommentsModerate, cancellationToken);
        if (statuses.Any(static s => s != CommentStatus.Approved) && !moderator)
        {
            return RequestIdentity.IsAuthenticated(http.User) ? CapabilityEndpointExtensions.Forbidden([Capabilities.CommentsModerate]) : CapabilityEndpointExtensions.Unauthenticated();
        }

        var contentId = ContentEndpoints.Long(q["contentId"]);
        if (!moderator && contentId is { } owner && await PublicContentAsync(http, contents, types, owner, cancellationToken) is null)
            return Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", owner);
        var publicTypes = types.All.Where(value => value.IsPublic).Select(value => value.Name).ToArray();
        var result = await comments.QueryAsync(new CommentQuery
        {
            ContentId = contentId,
            ContentStatuses = moderator ? [] : [ContentStatus.Published],
            ContentTypes = moderator ? [] : publicTypes.Length == 0 ? ["__no-public-content__"] : publicTypes,
            ExcludeProtectedContents = !moderator && contentId is null,
            PublicSearchOnly = !moderator,
            Statuses = statuses,
            ParentId = ContentEndpoints.Long(q["parent"]),
            Search = ContentEndpoints.Value(q["search"]),
            Page = page,
            PageSize = size,
            Order = string.Equals(ContentEndpoints.Value(q["order"]), "newest", StringComparison.OrdinalIgnoreCase) ? CommentOrder.NewestFirst : CommentOrder.OldestFirst,
        }, cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<CommentResponse>([.. result.Items.Select(c => Mappers.ToResponse(c, moderator))], result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> GetAsync(HttpContext http, long id, ICommentStore comments, IContentStore contents, IContentTypeRegistry types, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var comment = await comments.GetAsync(id, cancellationToken);
        var moderator = comment is not null && await checker.HasAsync(http.User, Capabilities.CommentsModerate, cancellationToken);
        if (comment is null || !moderator && (comment.Status != CommentStatus.Approved || await PublicContentAsync(http, contents, types, comment.ContentId, cancellationToken) is null))
        {
            return Problems.NotFound("Comment.CommentDoesNotExist", id);
        }

        return Results.Ok(Mappers.ToResponse(comment, moderator));
    }

    private static async Task<IResult> CreateAsync(HttpContext http, CommentWriteRequest body, ICommentStore comments, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var result = await comments.SaveAsync(Draft(http, body.ContentId, body.ParentId, body.AuthorName, body.AuthorEmail, body.AuthorUrl, body.Body), cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        var moderator = await checker.HasAsync(http.User, Capabilities.CommentsModerate, cancellationToken);
        return Results.Created($"/api/v1/comments/{result.Comment!.Id.ToString(CultureInfo.InvariantCulture)}", Mappers.ToResponse(result.Comment, moderator));
    }

    private static async Task<IResult> CreateFromFormAsync(HttpContext http, IAntiforgery antiforgery, ICommentStore comments, IStringLocalizer translator, ISiteOptions settings, ICommenterCookies commenter, ICommentPendingAccess pendingAccess, CancellationToken cancellationToken)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException ex)
        {
            return Problems.Detail(StatusCodes.Status403Forbidden, "Comment.MissingOrInvalidAntiForgeryToken", ex.Message);
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        if (!long.TryParse(form["contentId"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var contentId))
        {
            return Problems.BadRequest("Comment.ContentIdIsMissing");
        }

        long? parentId = long.TryParse(form["parentId"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedParent) ? parsedParent : null;
        var result = await comments.SaveAsync(Draft(http, contentId, parentId, form["authorName"].ToString(), form["authorEmail"].ToString(), form["authorUrl"].ToString(), form["body"].ToString()), cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        var returnUrl = form["returnUrl"].ToString();
        if (string.IsNullOrWhiteSpace(returnUrl) || !returnUrl.StartsWith('/') || returnUrl.StartsWith("//", StringComparison.Ordinal) || returnUrl.Contains('\\'))
        {
            returnUrl = "/";
        }

        // 只为刚成功提交的待审评论签发短期凭据，不把邮箱偏好当授权；其他状态不保留旧凭据。
        var comment = result.Comment!;
        var discussion = await settings.DiscussionAsync(cancellationToken);
        if (comment.UserId is null && comment.Status is CommentStatus.Approved or CommentStatus.Pending)
        {
            commenter.Write(discussion.ShowCommentCookiesOptIn && form["rememberCommenter"] == "yes"
                ? new CommenterDetails { Name = comment.AuthorName, Email = comment.AuthorEmail ?? "", Url = comment.AuthorUrl ?? "" } : null);
        }
        var id = comment.Id.ToString(CultureInfo.InvariantCulture);
        var parts = returnUrl.Split('#', 2)[0].Split('?', 2);
        var query = QueryHelpers.ParseQuery(parts.Length == 2 ? parts[1] : "");
        query.Remove("unapproved");
        query.Remove("moderation-hash");
        var target = LocalUrls.EncodeNonAscii(QueryHelpers.AddQueryString(parts[0], query));
        http.Response.Headers.CacheControl = "private, no-store";
        var pendingToken = comment.Status == CommentStatus.Pending ? pendingAccess.Issue(comment) : null;
        if (comment.Status is CommentStatus.Approved or CommentStatus.Pending && discussion.Paginate && comments is ICommentLocationStore locations)
        {
            var found = await locations.LocateAsync(new CommentLocationQuery([comment.Id], discussion.CommentsPerPage)
            { IncludeOwnPending = true, Threaded = CommentRules.ThreadDepth(discussion) > 1, ChronologicalPages = true }, cancellationToken);
            if (found.TryGetValue(comment.Id, out var location))
                target = CommentLinks.PageFor(target, location.Page == 1 && !discussion.DefaultLastPage ? 0 : location.Page, "");
        }
        else if (!discussion.Paginate)
        {
            target = CommentLinks.PageFor(target, 0, "");
        }

        return Results.Redirect(comment.Status switch
        {
            CommentStatus.Approved => target + "#comment-" + id,
            CommentStatus.Pending => QueryHelpers.AddQueryString(target, new Dictionary<string, string?> { ["unapproved"] = id, ["moderation-hash"] = pendingToken }) + "#comment-" + id,
            _ => target + "#comments",
        });
    }

    private static async Task<IResult> SetStatusAsync(long id, CommentStatusRequest body, ICommentStore comments, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!CommentStatus.All.Contains(body.Status, StringComparer.Ordinal))
        {
            return Problems.BadRequest("Comment.StatusDoesNotExistAvailable", body.Status, string.Join(" / ", CommentStatus.All));
        }

        // 走存储的 SetStatusAsync：移进垃圾 / 回收站同样记下原状态，后台的「恢复」「不是垃圾评论」回得去
        return Results.Ok(Mappers.ToResponse(await comments.SetStatusAsync(id, body.Status, cancellationToken), includePrivate: true));
    }

    private static async Task<IResult> DeleteAsync(long id, ICommentStore comments, IStringLocalizer translator, CancellationToken cancellationToken) =>
        await comments.DeleteAsync(id, cancellationToken) ? Results.NoContent() : Problems.NotFound("Comment.CommentDoesNotExist", id);

    private static async Task<IResult> TreeAsync(HttpContext http, string type, long id, IContentStore contents, IContentTypeRegistry types, ICommentStore comments, ICapabilityChecker checker, ISiteOptions options, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var moderator = await checker.HasAsync(http.User, Capabilities.CommentsModerate, cancellationToken);
        var content = moderator ? await contents.GetAsync(id, cancellationToken) : await PublicContentAsync(http, contents, types, id, cancellationToken);
        if (content is null || content.Type != type || !content.IsPublished)
        {
            return Problems.NotFound("BlockPreviewContext.ContentDoesNotExist", id);
        }

        var discussion = await options.DiscussionAsync(cancellationToken);
        var depth = CommentRules.ThreadDepth(discussion);
        var tree = comments is ICommentThreadStore threads
            ? (await threads.QueryThreadAsync(new CommentThreadQuery(id) { Threaded = depth > 1, ChronologicalPages = true }, cancellationToken)).Items
            : await comments.TreeAsync(id, cancellationToken);
        return Results.Ok(Mappers.ToResponse(tree, depth).ToArray());
    }

    private static async Task<Content?> PublicContentAsync(HttpContext http, IContentStore contents, IContentTypeRegistry types, long id, CancellationToken cancellationToken)
    {
        var page = await contents.QueryAsync(new ContentQuery { Ids = [id], Statuses = [ContentStatus.Published], PageSize = 1 }, cancellationToken);
        var content = page.Items.FirstOrDefault(value => value.Id == id && value.IsPublished && types.Find(value.Type)?.IsPublic == true);
        return content is null || (http.RequestServices.GetService<IContentPasswordGate>()?.IsLocked(content) ?? content.IsProtected) ? null : content;
    }

    private static CommentDraft Draft(HttpContext http, long contentId, long? parentId, string? authorName, string? authorEmail, string? authorUrl, string body)
    {
        var userId = http.User.GetUserId();
        return new CommentDraft(contentId)
        {
            ParentId = parentId,
            UserId = userId,
            AuthorName = userId is null ? (authorName ?? "").Trim() : "",
            AuthorEmail = userId is null ? authorEmail?.Trim() : null,
            AuthorUrl = userId is null ? authorUrl : null,
            Body = body,
            // 同 WordPress wp_new_comment：REMOTE_ADDR（反向代理后面由宿主的转发头中间件换成真实来源）与 HTTP_USER_AGENT（存储截到 254）
            IpAddress = ClientAddresses.Normalize(http.Connection.RemoteIpAddress),
            UserAgent = http.Request.Headers.UserAgent.ToString(),
        };
    }
}
