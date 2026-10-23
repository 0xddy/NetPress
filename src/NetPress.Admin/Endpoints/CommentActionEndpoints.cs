using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 评论审核页（35 P08）的表单动作：行操作、批量操作与行内回复都提交到 <c>POST /admin/_actions/comments</c>，做完写闪存 cookie、302 回列表。
/// 字段：<c>action</c>（<c>approve</c> / <c>pending</c> / <c>spam</c> / <c>trash</c> / <c>delete</c>，行操作把 ID 带在动作里 <c>approve:42</c>；
/// 回复是 <c>reply:42</c> + <c>body</c>）、<c>ids</c>（多个）、<c>returnUrl</c>、防伪令牌。整页要 <c>comments:moderate</c>。
/// </summary>
public static class CommentActionEndpoints
{
    /// <summary>评论动作的地址。</summary>
    public const string Path = "/admin/_actions/comments";

    private const string ListPath = "/admin/comments";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(Path, CommentsAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task CommentsAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        ICommentStore comments,
        ICapabilityChecker checker,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? ListPath;
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            AdminFlash.Error(http.Response, "表单已过期，请重试。");
            http.Response.Redirect(returnUrl);
            return;
        }

        if (!await checker.HasAsync(http.User, Capabilities.CommentsModerate, cancellationToken))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var action = form["action"].ToString();
        var ids = new List<long>();
        var colon = action.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0)
        {
            // 行操作与回复：approve:42、reply:42
            if (long.TryParse(action[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var single))
            {
                ids.Add(single);
            }

            action = action[..colon];
        }
        else
        {
            foreach (var raw in form["ids"])
            {
                if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                {
                    ids.Add(id);
                }
            }
        }

        if (ids.Count == 0)
        {
            AdminFlash.Error(http.Response, "没有选中任何项。");
            http.Response.Redirect(returnUrl);
            return;
        }

        if (action == CommentListService.Actions.Reply)
        {
            await ReplyAsync(http, comments, ids[0], form["body"].ToString(), cancellationToken);
        }
        else
        {
            await RunAsync(http, comments, action, ids, cancellationToken);
        }

        http.Response.Redirect(returnUrl);
    }

    private static async Task RunAsync(HttpContext http, ICommentStore comments, string action, List<long> ids, CancellationToken cancellationToken)
    {
        var (status, verb) = action switch
        {
            CommentListService.Actions.Approve => ((string?)CommentStatus.Approved, "通过"),
            CommentListService.Actions.Pending => (CommentStatus.Pending, "打回待审"),
            CommentListService.Actions.Spam => (CommentStatus.Spam, "标为垃圾"),
            CommentListService.Actions.Trash => (CommentStatus.Trashed, "移到回收站"),
            CommentListService.Actions.Delete => (null, "彻底删除"),
            _ => ("?", "?"),
        };
        if (verb == "?")
        {
            AdminFlash.Error(http.Response, "不认识的操作。");
            return;
        }

        var succeeded = 0;
        var failed = 0;
        foreach (var id in ids)
        {
            try
            {
                if (status is null)
                {
                    if (await comments.DeleteAsync(id, cancellationToken))
                    {
                        succeeded++;
                    }
                    else
                    {
                        failed++;
                    }

                    continue;
                }

                await comments.SetStatusAsync(id, status, cancellationToken);
                succeeded++;
            }
            catch (ContentException)
            {
                failed++;
            }
        }

        Report(http, verb, succeeded, failed);
    }

    private static async Task ReplyAsync(HttpContext http, ICommentStore comments, long parentId, string body, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            AdminFlash.Error(http.Response, "回复不能为空。");
            return;
        }

        var parent = await comments.GetAsync(parentId, cancellationToken);
        if (parent is null)
        {
            AdminFlash.Error(http.Response, "这条评论已不存在。");
            return;
        }

        try
        {
            var result = await comments.SaveAsync(
                new CommentDraft(parent.ContentId) { ParentId = parent.Id, UserId = http.User.GetUserId(), Body = body },
                cancellationToken);
            if (result.Vetoed)
            {
                AdminFlash.Error(http.Response, result.Messages.Count > 0 ? result.Messages[0] : "没有回复成。");
            }
            else
            {
                AdminFlash.Success(http.Response, "已回复。");
            }
        }
        catch (ContentException)
        {
            AdminFlash.Error(http.Response, "没有回复成。");
        }
    }

    private static void Report(HttpContext http, string verb, int succeeded, int failed)
    {
        if (succeeded == 0)
        {
            AdminFlash.Error(http.Response, failed == 1 ? $"没有{verb}这一条（已不存在）。" : $"{failed} 条都没有{verb}（已不存在）。");
        }
        else if (failed == 0)
        {
            AdminFlash.Success(http.Response, succeeded == 1 ? $"已{verb}。" : $"已{verb} {succeeded} 条。");
        }
        else
        {
            AdminFlash.Set(http.Response, "warning", $"已{verb} {succeeded} 条，{failed} 条失败。");
        }
    }
}
