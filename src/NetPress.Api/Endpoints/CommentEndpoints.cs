using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Kernel.Http;
using NetPress.Media;
using NetPress.Routing;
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
            + "order（newest 为最新的在前，缺省最早的在前）、page、pageSize；公开列表只含公开类型已发布且无密码的内容，指定 contentId 可读取有权访问的私密内容和已解锁的密码内容；有 comments:moderate 的调用方另得 authorEmail / authorIp / authorUserAgent");  // i18n: ignore
        group.MapGet("/{id:long}", GetAsync).WithName("GetComment");
        group.MapPost("/", CreateAsync).WithName("CreateComment").WithSummary("发评论（JSON）");  // i18n: ignore
        group.MapPost("/form", CreateFromFormAsync).WithName("CreateCommentForm").WithSummary("发评论（浏览器表单，带防伪字段，成功后跳回内容页）").DisableAntiforgery();  // i18n: ignore
        group.MapPatch("/{id:long}/status", SetStatusAsync).WithName("SetCommentStatus").RequireCapability(Capabilities.CommentsModerate);
        group.MapDelete("/{id:long}", DeleteAsync).WithName("DeleteComment").RequireCapability(Capabilities.CommentsModerate);
        api.MapGet("/content/{type}/{id:long}/comments", TreeAsync).WithTags("评论").WithName("ContentComments").WithSummary("某条内容的评论树（已通过的）");  // i18n: ignore
    }

    private static async Task<IResult> ListAsync(HttpContext http, ICommentStore comments, IContentStore contents, IContentTypeRegistry types, IContentAuthorizer authorizer, ICapabilityChecker checker, ApiOptions options, CancellationToken cancellationToken)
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
        Content? scoped = null;
        if (moderator)
        {
            NoStore(http);
        }
        else if (contentId is { } owner)
        {
            scoped = await ReadableContentAsync(http, contents, types, authorizer, owner, cancellationToken);
            if (scoped is null)
                return ReadNotFound(http, "BlockPreviewContext.ContentDoesNotExist", owner);
        }

        var attachments = !moderator && await AttachmentDiscussionEnabledAsync(http, cancellationToken);
        if (attachments)
            NoStore(http);
        var publicTypes = types.All.Where(value => value.IsPublic || attachments && value.Name == MediaContentType.Name).Select(value => value.Name).ToArray();
        var result = await comments.QueryAsync(new CommentQuery
        {
            ContentId = contentId,
            ContentStatuses = moderator ? [] : [scoped?.Status ?? ContentStatus.Published],
            ContentTypes = moderator ? [] : publicTypes.Length == 0 ? ["__no-public-content__"] : publicTypes,
            ExcludeProtectedContents = !moderator && scoped?.IsProtected != true,
            ExcludeRestrictedAttachmentParents = attachments && scoped is null,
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

    private static async Task<IResult> GetAsync(HttpContext http, long id, ICommentStore comments, IContentStore contents, IContentTypeRegistry types, IContentAuthorizer authorizer, ICapabilityChecker checker, CancellationToken cancellationToken)
    {
        var comment = await comments.GetAsync(id, cancellationToken);
        var moderator = comment is not null && await checker.HasAsync(http.User, Capabilities.CommentsModerate, cancellationToken);
        if (comment is null || !moderator && (comment.Status != CommentStatus.Approved || await ReadableContentAsync(http, contents, types, authorizer, comment.ContentId, cancellationToken) is null))
        {
            return ReadNotFound(http, "Comment.CommentDoesNotExist", id);
        }

        if (moderator)
            NoStore(http);
        return Results.Ok(Mappers.ToResponse(comment, moderator));
    }

    private static async Task<IResult> CreateAsync(HttpContext http, CommentWriteRequest body, ICommentStore comments, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var result = await comments.SaveAsync(Draft(http, body.ContentId, body.ParentId, body.AuthorName, body.AuthorEmail, body.AuthorUrl, body.Body), cancellationToken);
        if (result.Discarded)
        {
            NoStore(http);
            return Results.Accepted();
        }

        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        var moderator = await checker.HasAsync(http.User, Capabilities.CommentsModerate, cancellationToken);
        return Results.Created($"/api/v1/comments/{result.Comment!.Id.ToString(CultureInfo.InvariantCulture)}", Mappers.ToResponse(result.Comment, moderator));
    }

    private static async Task<IResult> CreateFromFormAsync(HttpContext http, IAntiforgery antiforgery, ICommentStore comments, IContentStore contents, IPermalinkRouter router, ISiteOptions settings, ICommenterCookies commenter, ICommentPendingAccess pendingAccess, CancellationToken cancellationToken)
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
        if (result.Discarded)
        {
            NoStore(http);
            var owner = await contents.GetAsync(contentId, cancellationToken);
            if (owner is null || router.PermalinkFor(owner) is not { } ownerPermalink)
                return Results.Redirect("/");
            return Results.Redirect(CommentReturnUrl(ownerPermalink, form["returnUrl"].ToString()) + "#comments");
        }

        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        var comment = result.Comment!;
        var discussion = await settings.DiscussionAsync(cancellationToken);
        if (comment.UserId is null && comment.Status is CommentStatus.Approved or CommentStatus.Pending)
        {
            commenter.Write(discussion.ShowCommentCookiesOptIn && form["rememberCommenter"] == "yes"
                ? new CommenterDetails { Name = comment.AuthorName, Email = comment.AuthorEmail ?? "", Url = comment.AuthorUrl ?? "" } : null);
        }

        NoStore(http);
        var content = await contents.GetAsync(comment.ContentId, cancellationToken);
        if (content is null || router.PermalinkFor(content) is not { } permalink)
            return Results.Redirect("/");

        var id = comment.Id.ToString(CultureInfo.InvariantCulture);
        var target = CommentReturnUrl(permalink, form["returnUrl"].ToString());
        // 只为刚写入的待审评论签发短期凭据，跳转地址不沿用旧凭据。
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

    private static string CommentReturnUrl(string permalink, string returnUrl)
    {
        var canonical = permalink.Split('#', 2)[0].Split('?', 2);
        var query = QueryHelpers.ParseQuery(canonical.Length == 2 ? canonical[1] : "");
        // 朴素固定链接用查询参数标识文章，路径相同也必须验证这些参数。
        if (returnUrl.StartsWith('/') && !returnUrl.StartsWith("//", StringComparison.Ordinal) && !returnUrl.Contains('\\'))
        {
            var requested = returnUrl.Split('#', 2)[0].Split('?', 2);
            if (string.Equals(PathString.FromUriComponent(requested[0]).Value?.TrimEnd('/'), PathString.FromUriComponent(canonical[0]).Value?.TrimEnd('/'), StringComparison.Ordinal))
            {
                var values = QueryHelpers.ParseQuery(requested.Length == 2 ? requested[1] : "");
                if (query.All(pair => values.TryGetValue(pair.Key, out var actual) && actual.SequenceEqual(pair.Value)))
                    query = values;
            }
        }

        query.Remove("unapproved");
        query.Remove("moderation-hash");
        return LocalUrls.EncodeNonAscii(QueryHelpers.AddQueryString(canonical[0], query));
    }

    private static async Task<IResult> SetStatusAsync(long id, CommentStatusRequest body, ICommentStore comments, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!CommentStatus.All.Contains(body.Status, StringComparer.Ordinal))
        {
            return Problems.BadRequest("Comment.StatusDoesNotExistAvailable", body.Status, string.Join(" / ", CommentStatus.All));
        }

        // 走存储的 SetStatusWithOriginAsync：移进垃圾 / 回收站同样记下原状态，后台的「恢复」「不是垃圾评论」回得去
        return Results.Ok(Mappers.ToResponse(await comments.SetStatusWithOriginAsync(id, body.Status, CommentChangeOrigin.Manual, cancellationToken), includePrivate: true));
    }

    private static async Task<IResult> DeleteAsync(long id, ICommentStore comments, IStringLocalizer translator, CancellationToken cancellationToken) =>
        await comments.DeleteAsync(id, cancellationToken) ? Results.NoContent() : Problems.NotFound("Comment.CommentDoesNotExist", id);

    private static async Task<IResult> TreeAsync(HttpContext http, string type, long id, IContentStore contents, IContentTypeRegistry types, IContentAuthorizer authorizer, ICommentStore comments, ICapabilityChecker checker, ISiteOptions options, CancellationToken cancellationToken)
    {
        var moderator = await checker.HasAsync(http.User, Capabilities.CommentsModerate, cancellationToken);
        var content = moderator ? await contents.GetAsync(id, cancellationToken) : null;
        // 单篇讨论树的私密、附件和密码限制不因评论审核权限而解除。
        if (!moderator || content?.Status == ContentStatus.Private || content?.Type == MediaContentType.Name ||
            content?.IsProtected == true && !await authorizer.CanAsync(http.User, ContentOperation.Edit, content, cancellationToken))
        {
            content = await ReadableContentAsync(http, contents, types, authorizer, id, cancellationToken);
        }
        if (content is null || content.Type != type || content.Status is not (ContentStatus.Published or ContentStatus.Private))
        {
            return ReadNotFound(http, "BlockPreviewContext.ContentDoesNotExist", id);
        }

        if (moderator)
            NoStore(http);
        var discussion = await options.DiscussionAsync(cancellationToken);
        var depth = CommentRules.ThreadDepth(discussion);
        var tree = comments is ICommentThreadStore threads
            ? (await threads.QueryThreadAsync(new CommentThreadQuery(id) { Threaded = depth > 1, ChronologicalPages = true }, cancellationToken)).Items
            : await comments.TreeAsync(id, cancellationToken);
        return Results.Ok(Mappers.ToResponse(tree, depth).ToArray());
    }

    private static async Task<Content?> ReadableContentAsync(HttpContext http, IContentStore contents, IContentTypeRegistry types, IContentAuthorizer authorizer, long id, CancellationToken cancellationToken)
    {
        var user = http.User;
        var signedIn = user.Identity?.IsAuthenticated == true && !user.IsSystem() && user.GetUserId() is > 0;
        var page = await contents.QueryAsync(new ContentQuery
        {
            Ids = [id],
            Statuses = signedIn ? [ContentStatus.Published, ContentStatus.Private] : [ContentStatus.Published],
            PageSize = 1,
            NoCache = true,
        }, cancellationToken);
        var content = page.Items.FirstOrDefault(value => value.Id == id);
        if (content is null || content.Status is not (ContentStatus.Published or ContentStatus.Private) ||
            content.Status == ContentStatus.Private && (!signedIn || !await authorizer.CanAsync(user, ContentOperation.Read, content, cancellationToken)) ||
            (http.RequestServices.GetService<IContentPasswordGate>()?.IsLocked(content) ?? content.IsProtected))
        {
            return null;
        }

        if (content.Type == MediaContentType.Name)
        {
            NoStore(http);
            return await AttachmentDiscussionEnabledAsync(http, cancellationToken) &&
                http.RequestServices.GetService<IAttachmentPageAccess>() is { } access &&
                await access.FindAsync(content.Id, user, cancellationToken) is not null ? content : null;
        }

        if (types.Find(content.Type)?.IsPublic != true)
            return null;

        if (content.Status == ContentStatus.Private || content.IsProtected)
            NoStore(http);
        return content;
    }

    private static async Task<bool> AttachmentDiscussionEnabledAsync(HttpContext http, CancellationToken cancellationToken) =>
        http.RequestServices.GetService<ISiteOptions>() is { } options && (await options.MediaAsync(cancellationToken)).AttachmentPagesEnabled;

    private static IResult ReadNotFound(HttpContext http, string key, long id)
    {
        NoStore(http);
        return Problems.NotFound(key, id);
    }

    private static void NoStore(HttpContext http)
    {
        http.Features.Get<IPageCacheFeature>()?.Exclude();
        http.Response.Headers.CacheControl = "private, no-store";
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
