using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Admin.Components.Shared;
using NetPress.Admin.Services;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Kernel.Http;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 评论审核页（35 P08）的动作：行操作、批量操作、回复与快速编辑都提交到 <c>POST /admin/_actions/comments</c>。
/// 字段：<c>action</c>（<c>approve</c> / <c>pending</c> / <c>spam</c> / <c>unspam</c> / <c>trash</c> / <c>untrash</c> / <c>delete</c>，行操作把 ID 带在动作里
/// <c>approve:42</c>；回复是 <c>reply:42</c> + <c>body</c>；快速编辑是 <c>edit:42</c> + <c>body</c>，访客评论另有 <c>authorName</c> / <c>authorEmail</c> / <c>authorUrl</c>）、
/// <c>ids</c>（批量，多个）、<c>from.{id}</c>（撤销时恢复到的状态）、<c>returnUrl</c>、防伪令牌。整页要 <c>comments:moderate</c>。
/// <para>
/// 表单提交（没有脚本）：做完 302 回 <c>returnUrl</c>，改状态的带 WordPress 那样的参数（<c>approved=1</c>、<c>trashed=2&amp;ids=…</c>），页面据此出提示；
/// 回复与出错写闪存 cookie。带 <c>ajax=1</c>（npui.js 就地完成，照 WordPress 的 admin-ajax）：回 JSON <see cref="CommentActionResponse"/>——
/// 新状态、发起页筛选下的各种计数、这篇内容的评论数，回复 / 快速编辑另带重画的那一行（<see cref="CommentRow"/>）。
/// </para>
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
        IContentStore contents,
        CommentListService lists,
        ICapabilityChecker checker,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var ajax = form["ajax"].ToString() == "1";
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? ListPath;
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            if (ajax)
            {
                await JsonAsync(http, StatusCodes.Status400BadRequest, Fail(translator["AccountAction.TheFormHasExpiredPleaseRefreshThePage"].Value), cancellationToken);
                return;
            }

            AdminFlash.Error(http.Response, translator["AdminAction.TheFormHasExpiredPleaseTryAgain"].Value);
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
            // 行操作、回复与快速编辑：approve:42、reply:42、edit:42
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

        if (action == CommentListService.Actions.Delete)
        {
            // 同一请求只执行一次删除，避免重复 ID 将刚移入回收站的评论永久删除。
            ids = ids.Distinct().ToList();
        }

        if (ids.Count == 0)
        {
            if (ajax)
            {
                await JsonAsync(http, StatusCodes.Status400BadRequest, Fail(translator["AccountAction.NoItemsSelected"].Value), cancellationToken);
                return;
            }

            AdminFlash.Error(http.Response, translator["AccountAction.NoItemsSelected"].Value);
            http.Response.Redirect(returnUrl);
            return;
        }

        var query = ListQuery.Parse(returnUrl);
        if (ajax)
        {
            var response = action switch
            {
                CommentListService.Actions.Reply => await ReplyAsync(http, comments, contents, lists, query, ids[0], form, translator, cancellationToken),
                CommentListService.Actions.Edit => await EditAsync(http, comments, lists, query, ids[0], form, translator, cancellationToken),
                _ => await StatusAsync(comments, lists, query, action, ids[0], form, translator, cancellationToken),
            };
            // 没做成（空正文、评论已不存在……）也回 200：脚本按 ok 判断，浏览器控制台不报资源加载失败（WordPress 的 admin-ajax 同样回 200）
            await JsonAsync(http, StatusCodes.Status200OK, response, cancellationToken);
            return;
        }

        switch (action)
        {
            case CommentListService.Actions.Reply:
                var replied = await ReplyAsync(http, comments, contents, lists, query, ids[0], form, translator, cancellationToken);
                if (replied.Ok)
                {
                    AdminFlash.Success(http.Response, translator["CommentAction.ReplyPosted"].Value);
                }
                else
                {
                    AdminFlash.Error(http.Response, replied.Error ?? translator["CommentAction.TheReplyWasNotPosted"].Value);
                }

                http.Response.Redirect(returnUrl);
                return;
            case CommentListService.Actions.Edit:
                var edited = await EditAsync(http, comments, lists, query, ids[0], form, translator, cancellationToken);
                if (edited.Ok)
                {
                    AdminFlash.Success(http.Response, translator["CommentAction.CommentUpdated"].Value);
                }
                else
                {
                    AdminFlash.Error(http.Response, edited.Error ?? translator["CommentAction.NothingWasUpdated"].Value);
                }

                http.Response.Redirect(returnUrl);
                return;
            default:
                http.Response.Redirect(await RunAsync(http, comments, action, ids, form, returnUrl, translator, cancellationToken));
                return;
        }
    }

    /// <summary>没有脚本时改状态（单条或批量）：做完回到发起页，地址带 WordPress 那样的结果参数。</summary>
    private static async Task<string> RunAsync(HttpContext http, ICommentStore comments, string action, List<long> ids, IFormCollection form, string returnUrl, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        string? target;
        try
        {
            target = CommentListService.TargetStatus(action);
        }
        catch (ArgumentOutOfRangeException)
        {
            AdminFlash.Error(http.Response, translator["AccountAction.UnrecognizedAction"].Value);
            return returnUrl;
        }

        var done = new List<(long Id, string From)>();
        var failed = 0;
        var conflicted = false;
        foreach (var id in ids)
        {
            try
            {
                var before = target is null
                    ? await comments.TrashOrDeleteAsync(id, cancellationToken)
                    : await comments.GetAsync(id, cancellationToken);
                if (before is null)
                {
                    failed++;
                    continue;
                }

                if (target is not null)
                {
                    await comments.SetStatusAsync(id, Restore(action, before, form) ?? target, cancellationToken);
                }

                done.Add((id, before.Status));
            }
            catch (ContentConflictException) when (action == CommentListService.Actions.Delete)
            {
                conflicted = true;
            }
            catch (ContentException)
            {
                failed++;
            }
        }

        if (done.Count == 0)
        {
            AdminFlash.Error(http.Response, conflicted
                ? translator["CommentAction.ThisCommentWasJustChangedBySomeoneElseRefreshThe"].Value
                : failed == 1 ? translator["CommentAction.ThisCommentNoLongerExists"].Value : translator["CommentAction.NoneOfTheCommentsExistAnyMore", failed].Value);
            return returnUrl;
        }

        if (failed > 0 || conflicted)
        {
            var warning = failed > 0 ? translator["CommentAction.CommentsNoLongerExist", failed].Value : "";
            if (conflicted)
            {
                warning = (warning + " " + translator["CommentAction.ThisCommentWasJustChangedBySomeoneElseRefreshThe"].Value).Trim();
            }

            AdminFlash.Set(http.Response, "warning", warning);
        }

        // 照 WordPress：approved=1、unapproved=…、spammed=2&ids=…（「撤销」要知道每条原来是什么状态：id:状态）
        var query = ListQuery.Parse(returnUrl);
        foreach (var key in CommentListService.NoticeKeys)
        {
            query = ListQuery.Parse(query.With(key, null, resetPage: false));
        }

        if (action == CommentListService.Actions.Delete)
        {
            var trashed = done.Where(static d => !CommentStatus.CanPermanentlyDelete(d.From)).ToList();
            var deleted = done.Count - trashed.Count;
            var result = query.With("trashed", trashed.Count.ToString(CultureInfo.InvariantCulture), resetPage: false);
            result = ListQuery.Parse(result).With("deleted", deleted.ToString(CultureInfo.InvariantCulture), resetPage: false);
            return trashed.Count == 0 ? result : ListQuery.Parse(result).With("ids", string.Join(',', trashed.Select(static d => d.Id.ToString(CultureInfo.InvariantCulture) + ":" + d.From)), resetPage: false);
        }

        var param = action switch
        {
            CommentListService.Actions.Approve => "approved",
            CommentListService.Actions.Pending => "unapproved",
            CommentListService.Actions.Spam => "spammed",
            CommentListService.Actions.Unspam => "unspammed",
            CommentListService.Actions.Trash => "trashed",
            CommentListService.Actions.Untrash => "untrashed",
            _ => "deleted",
        };
        var url = query.With(param, done.Count.ToString(CultureInfo.InvariantCulture), resetPage: false);
        if (action is CommentListService.Actions.Spam or CommentListService.Actions.Trash)
        {
            url = ListQuery.Parse(url).With("ids", string.Join(',', done.Select(static d => d.Id.ToString(CultureInfo.InvariantCulture) + ":" + d.From)), resetPage: false);
        }

        return url;
    }

    /// <summary>「恢复」「不是垃圾评论」回到的状态（两条路径共用 <see cref="CommentListService.RestoreStatus"/>）：撤销带来的 <c>from.{id}</c> → 评论记着的原状态 → 待审；别的动作为 <see langword="null"/>。</summary>
    private static string? Restore(string action, Comment comment, IFormCollection form) =>
        CommentListService.RestoreStatus(action, comment, form["from." + comment.Id.ToString(CultureInfo.InvariantCulture)].ToString());

    /// <summary>就地改状态（行操作与撤销）。</summary>
    private static async Task<CommentActionResponse> StatusAsync(ICommentStore comments, CommentListService lists, ListQuery query, string action, long id, IFormCollection form, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        string? target;
        try
        {
            target = CommentListService.TargetStatus(action);
        }
        catch (ArgumentOutOfRangeException)
        {
            return Fail(translator["AccountAction.UnrecognizedAction"].Value);
        }

        Comment? before;
        string? status;
        try
        {
            before = target is null
                ? await comments.TrashOrDeleteAsync(id, cancellationToken)
                : await comments.GetAsync(id, cancellationToken);
            if (before is null)
            {
                return Fail(translator["CommentAction.ThisCommentNoLongerExists"].Value);
            }

            if (target is null)
            {
                status = CommentStatus.CanPermanentlyDelete(before.Status) ? null : CommentStatus.Trashed;
            }
            else
            {
                // 「恢复」「不是垃圾评论」与撤销：回到原来的状态（撤销时脚本把原状态放在 from.{id} 里，否则用评论记着的）；别的动作不看 from
                status = (await comments.SetStatusAsync(id, Restore(action, before, form) ?? target, cancellationToken)).Status;
            }
        }
        catch (ContentConflictException) when (action == CommentListService.Actions.Delete)
        {
            return Fail(translator["CommentAction.ThisCommentWasJustChangedBySomeoneElseRefreshThe"].Value);
        }
        catch (ContentException)
        {
            return Fail(translator["CommentAction.ThisCommentNoLongerExists"].Value);
        }

        return await DoneAsync(lists, query, id, before.ContentId, status, cancellationToken);
    }

    /// <summary>回复：照 wp_ajax_replyto_comment——内容没发布不能回复；回复待审的那条时先批准它（「批准并回复」）。</summary>
    private static async Task<CommentActionResponse> ReplyAsync(HttpContext http, ICommentStore comments, IContentStore contents, CommentListService lists, ListQuery query, long parentId, IFormCollection form, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var body = form["body"].ToString();
        if (string.IsNullOrWhiteSpace(body))
        {
            return Fail(translator["CommentAction.PleaseEnterYourCommentText"].Value);
        }

        var parent = await comments.GetAsync(parentId, cancellationToken);
        if (parent is null)
        {
            return Fail(translator["CommentAction.ThisCommentNoLongerExists"].Value);
        }

        if (await contents.GetAsync(parent.ContentId, cancellationToken) is not { IsPublished: true })
        {
            return Fail(translator["CommentAction.YouCannotReplyToACommentOnADraftPost"].Value);
        }

        long? approvedParent = null;
        try
        {
            if (parent.Status == CommentStatus.Pending)
            {
                await comments.SetStatusAsync(parent.Id, CommentStatus.Approved, cancellationToken);
                approvedParent = parent.Id;
            }

            // 同 WordPress 后台回复：也记 REMOTE_ADDR 与浏览器用户代理（存储截到 254）
            var result = await comments.SaveAsync(
                new CommentDraft(parent.ContentId)
                {
                    ParentId = parent.Id,
                    UserId = http.User.GetUserId(),
                    Body = body,
                    IpAddress = ClientAddresses.Normalize(http.Connection.RemoteIpAddress),
                    UserAgent = http.Request.Headers.UserAgent.ToString(),
                },
                cancellationToken);
            if (result.Vetoed || result.Comment is null)
            {
                return Fail(result.Messages.Count > 0 ? result.Messages[0] : translator["CommentAction.TheReplyWasNotPosted"].Value);
            }

            var done = await DoneAsync(lists, query, result.Comment.Id, parent.ContentId, result.Comment.Status, cancellationToken);
            return done with { Row = await RenderRowAsync(http, lists, query, result.Comment.Id, cancellationToken), ParentApproved = approvedParent };
        }
        catch (ContentException)
        {
            return Fail(translator["CommentAction.TheReplyWasNotPosted"].Value);
        }
    }

    /// <summary>快速编辑：改正文；访客评论连名字与邮箱一起改（登录用户的跟着账户走）。</summary>
    private static async Task<CommentActionResponse> EditAsync(HttpContext http, ICommentStore comments, CommentListService lists, ListQuery query, long id, IFormCollection form, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var body = form["body"].ToString();
        if (string.IsNullOrWhiteSpace(body))
        {
            return Fail(translator["CommentAction.PleaseEnterYourCommentText"].Value);
        }

        var comment = await comments.GetAsync(id, cancellationToken);
        if (comment is null)
        {
            return Fail(translator["CommentAction.ThisCommentNoLongerExists"].Value);
        }

        var draft = comment.ToDraft() with { Body = body };
        if (comment.UserId is null)
        {
            draft = draft with
            {
                AuthorName = form.ContainsKey("authorName") ? form["authorName"].ToString() : comment.AuthorName,
                AuthorEmail = form.ContainsKey("authorEmail") ? form["authorEmail"].ToString() : comment.AuthorEmail,
                AuthorUrl = form.ContainsKey("authorUrl") ? form["authorUrl"].ToString() : comment.AuthorUrl,
            };
        }

        try
        {
            var result = await comments.SaveAsync(draft, cancellationToken);
            if (result.Vetoed || result.Comment is null)
            {
                return Fail(result.Messages.Count > 0 ? result.Messages[0] : translator["CommentAction.NothingWasUpdated"].Value);
            }

            var done = await DoneAsync(lists, query, id, comment.ContentId, result.Comment.Status, cancellationToken);
            return done with { Row = await RenderRowAsync(http, lists, query, id, cancellationToken) };
        }
        catch (ContentConflictException)
        {
            return Fail(translator["CommentAction.ThisCommentWasJustChangedBySomeoneElseRefreshThe"].Value);
        }
        catch (ContentException)
        {
            return Fail(translator["CommentAction.NothingWasUpdated"].Value);
        }
    }

    private static async Task<CommentActionResponse> DoneAsync(CommentListService lists, ListQuery query, long id, long contentId, string? status, CancellationToken cancellationToken)
    {
        var counts = await lists.CountsAsync(query, cancellationToken);
        var (approved, pending) = await lists.TallyAsync(contentId, cancellationToken);
        return new CommentActionResponse
        {
            Ok = true,
            Id = id,
            Status = status,
            Counts = counts,
            Post = new CommentPostTally(contentId, approved, pending),
        };
    }

    /// <summary>用评论页同一个组件把一行画成 HTML（HtmlRenderer，跑在这次请求的服务作用域里）。</summary>
    private static async Task<string?> RenderRowAsync(HttpContext http, CommentListService lists, ListQuery query, long id, CancellationToken cancellationToken)
    {
        // 没有脚本的表单提交整页回来，用不着这一行
        if (http.Request.Form["ajax"].ToString() != "1" || await lists.RowAsync(id, query, cancellationToken) is not { } row)
        {
            return null;
        }

        await using var renderer = new HtmlRenderer(http.RequestServices, http.RequestServices.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<CommentRow>(ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(CommentRow.Row)] = row }));
            return output.ToHtmlString();
        });
    }

    private static CommentActionResponse Fail(string error) => new() { Ok = false, Error = error };

    private static Task JsonAsync(HttpContext http, int status, CommentActionResponse body, CancellationToken cancellationToken)
    {
        http.Response.StatusCode = status;
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.WriteAsJsonAsync(body, CommentActionJsonContext.Default.CommentActionResponse, cancellationToken: cancellationToken);
    }
}

/// <summary>一篇内容下的评论数（「回复至」列的气泡）。</summary>
/// <param name="Id">内容 ID。</param>
/// <param name="Approved">已批准。</param>
/// <param name="Pending">待审。</param>
public sealed record CommentPostTally(long Id, int Approved, int Pending);

/// <summary>就地完成一个评论动作的结果。</summary>
public sealed record CommentActionResponse
{
    /// <summary>做成了没有。</summary>
    public bool Ok { get; init; }

    /// <summary>动的那条评论（回复时是新评论）。</summary>
    public long? Id { get; init; }

    /// <summary>新状态；永久删除为 <see langword="null"/>。</summary>
    public string? Status { get; init; }

    /// <summary>没做成的原因（WordPress 的原话）。</summary>
    public string? Error { get; init; }

    /// <summary>发起页筛选下的各种计数。</summary>
    public CommentCounts? Counts { get; init; }

    /// <summary>这篇内容下的评论数。</summary>
    public CommentPostTally? Post { get; init; }

    /// <summary>回复 / 快速编辑后重画的那一行（<c>&lt;tr&gt;</c>）。</summary>
    public string? Row { get; init; }

    /// <summary>回复时顺带批准的那条（被回复的待审评论）。</summary>
    public long? ParentApproved { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CommentActionResponse))]
internal sealed partial class CommentActionJsonContext : JsonSerializerContext;
