using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Api.Models;
using NetPress.Comments;
using NetPress.Contents;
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
        var group = api.MapGroup("/comments").WithTags("评论");
        group.MapGet("/", ListAsync).WithName("ListComments").WithSummary("列出评论：contentId、status（非 approved 要 comments:moderate）、parent、page、pageSize");
        group.MapGet("/{id:long}", GetAsync).WithName("GetComment");
        group.MapPost("/", CreateAsync).WithName("CreateComment").WithSummary("发评论（JSON）");
        group.MapPost("/form", CreateFromFormAsync).WithName("CreateCommentForm").WithSummary("发评论（浏览器表单，带防伪字段，成功后跳回内容页）").DisableAntiforgery();
        group.MapPatch("/{id:long}/status", SetStatusAsync).WithName("SetCommentStatus").RequireCapability(Capabilities.CommentsModerate);
        group.MapDelete("/{id:long}", DeleteAsync).WithName("DeleteComment").RequireCapability(Capabilities.CommentsModerate);
        api.MapGet("/content/{type}/{id:long}/comments", TreeAsync).WithTags("评论").WithName("ContentComments").WithSummary("某条内容的评论树（已通过的）");
    }

    private static async Task<IResult> ListAsync(HttpContext http, ICommentStore comments, ICapabilityChecker checker, ApiOptions options, CancellationToken cancellationToken)
    {
        var q = http.Request.Query;
        var (page, size) = Paging.Read(http, CommentQuery.DefaultPageSize, options.MaxPageSize);
        var statuses = ContentEndpoints.Split(q["status"]);
        if (statuses.Count == 0)
        {
            statuses = [CommentStatus.Approved];
        }

        if (statuses.Any(static s => s != CommentStatus.Approved) && !await checker.HasAsync(http.User, Capabilities.CommentsModerate, cancellationToken))
        {
            return RequestIdentity.IsAuthenticated(http.User) ? CapabilityEndpointExtensions.Forbidden([Capabilities.CommentsModerate]) : CapabilityEndpointExtensions.Unauthenticated();
        }

        var result = await comments.QueryAsync(new CommentQuery
        {
            ContentId = ContentEndpoints.Long(q["contentId"]),
            Statuses = statuses,
            ParentId = ContentEndpoints.Long(q["parent"]),
            Search = ContentEndpoints.Value(q["search"]),
            Page = page,
            PageSize = size,
            Order = string.Equals(ContentEndpoints.Value(q["order"]), "newest", StringComparison.OrdinalIgnoreCase) ? CommentOrder.NewestFirst : CommentOrder.OldestFirst,
        }, cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<CommentResponse>([.. result.Items.Select(c => Mappers.ToResponse(c))], result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> GetAsync(HttpContext http, long id, ICommentStore comments, ICapabilityChecker checker, CancellationToken cancellationToken)
    {
        var comment = await comments.GetAsync(id, cancellationToken);
        if (comment is null || (comment.Status != CommentStatus.Approved && !await checker.HasAsync(http.User, Capabilities.CommentsModerate, cancellationToken)))
        {
            return Problems.NotFound($"评论 {id} 不存在");
        }

        return Results.Ok(Mappers.ToResponse(comment));
    }

    private static async Task<IResult> CreateAsync(HttpContext http, CommentWriteRequest body, ICommentStore comments, CancellationToken cancellationToken)
    {
        var result = await comments.SaveAsync(Draft(http, body.ContentId, body.ParentId, body.AuthorName, body.AuthorEmail, body.AuthorUrl, body.Body), cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        return Results.Created($"/api/v1/comments/{result.Comment!.Id.ToString(CultureInfo.InvariantCulture)}", Mappers.ToResponse(result.Comment));
    }

    private static async Task<IResult> CreateFromFormAsync(HttpContext http, IAntiforgery antiforgery, ICommentStore comments, CancellationToken cancellationToken)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException ex)
        {
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "缺少或无效的防伪令牌", detail: ex.Message);
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        if (!long.TryParse(form["contentId"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var contentId))
        {
            return Problems.BadRequest("缺少 contentId");
        }

        long? parentId = long.TryParse(form["parentId"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedParent) ? parsedParent : null;
        var result = await comments.SaveAsync(Draft(http, contentId, parentId, form["authorName"].ToString(), form["authorEmail"].ToString(), form["authorUrl"].ToString(), form["body"].ToString()), cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        var returnUrl = form["returnUrl"].ToString();
        if (string.IsNullOrWhiteSpace(returnUrl) || !returnUrl.StartsWith('/') || returnUrl.StartsWith("//", StringComparison.Ordinal))
        {
            returnUrl = "/";
        }

        // 内容别名可能带中文：Location 头只能是 ASCII。待审的评论前台看不见，所以回到评论区并带上 unapproved（同 WordPress），由模板提示「正在等待审核」
        var comment = result.Comment!;
        var id = comment.Id.ToString(CultureInfo.InvariantCulture);
        var target = LocalUrls.EncodeNonAscii(returnUrl);
        return Results.Redirect(comment.IsApproved
            ? target + "#comment-" + id
            : target + (target.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "unapproved=" + id + "#comments");
    }

    private static async Task<IResult> SetStatusAsync(long id, CommentStatusRequest body, ICommentStore comments, CancellationToken cancellationToken)
    {
        if (!CommentStatus.All.Contains(body.Status, StringComparer.Ordinal))
        {
            return Problems.BadRequest($"状态 {body.Status} 不存在，可选：{string.Join(" / ", CommentStatus.All)}");
        }

        return Results.Ok(Mappers.ToResponse(await comments.SetStatusAsync(id, body.Status, cancellationToken)));
    }

    private static async Task<IResult> DeleteAsync(long id, ICommentStore comments, CancellationToken cancellationToken) =>
        await comments.DeleteAsync(id, cancellationToken) ? Results.NoContent() : Problems.NotFound($"评论 {id} 不存在");

    private static async Task<IResult> TreeAsync(string type, long id, IContentStore contents, ICommentStore comments, CancellationToken cancellationToken)
    {
        var content = await contents.GetAsync(id, cancellationToken);
        if (content is null || content.Type != type || !content.IsPublished)
        {
            return Problems.NotFound($"内容 {id} 不存在");
        }

        var tree = await comments.TreeAsync(id, cancellationToken);
        return Results.Ok(tree.Select(Mappers.ToResponse).ToArray());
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
            IpAddress = http.Connection.RemoteIpAddress?.ToString(),
        };
    }
}
