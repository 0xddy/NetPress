using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Localization;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>编辑评论页表单里的值（字符串形态）：从评论生成用来回填，从表单解析用来保存；没存成时原样回到页面。</summary>
public sealed record CommentEditInput
{
    /// <summary>显示名称（访客评论可改；登录用户的跟着账户走）。</summary>
    public string AuthorName { get; init; } = "";

    /// <summary>邮箱。</summary>
    public string AuthorEmail { get; init; } = "";

    /// <summary>网址。</summary>
    public string AuthorUrl { get; init; } = "";

    /// <summary>正文。</summary>
    public string Content { get; init; } = "";

    /// <summary>状态：已批准 / 待审 / 垃圾三选一。</summary>
    public string Status { get; init; } = CommentStatus.Pending;

    /// <summary>年（WordPress 的 <c>aa</c>）。</summary>
    public string Year { get; init; } = "";

    /// <summary>月，两位（<c>mm</c>）。</summary>
    public string Month { get; init; } = "";

    /// <summary>日（<c>jj</c>）。</summary>
    public string Day { get; init; } = "";

    /// <summary>时（<c>hh</c>）。</summary>
    public string Hour { get; init; } = "";

    /// <summary>分（<c>mn</c>）。</summary>
    public string Minute { get; init; } = "";

    /// <summary>上级评论；0 是顶级评论。</summary>
    public long ParentId { get; init; }

    /// <summary>打开时的版本号（并发检查）。</summary>
    public int Version { get; init; }

    /// <summary>从哪一页点进来的（WordPress 的 <c>referredby</c>）：更新后回到那里；没有为 <see langword="null"/>。</summary>
    public string? ReferredBy { get; init; }
}

/// <summary>「上级评论」下拉里的一项（WordPress 的 «作者: 摘要…»）。</summary>
/// <param name="Id">评论 ID。</param>
/// <param name="Author">作者名（确定后写进「回复给：」）。</param>
/// <param name="Label">选项文字。</param>
public sealed record CommentEditParent(long Id, string Author, string Label);

/// <summary>编辑评论页（WordPress comment.php?action=editcomment）的数据。</summary>
public sealed record CommentEditModel
{
    /// <summary>正在编辑的评论（库里的值）。</summary>
    public required Comment Comment { get; init; }

    /// <summary>表单值。</summary>
    public required CommentEditInput Input { get; init; }

    /// <summary>访客评论：显示名称、邮箱、网址可改；登录用户的评论这三项跟着账户走，只读。</summary>
    public bool IsGuest => Comment.UserId is null;

    /// <summary>不能编辑时整页只显示的一句话（评论在回收站里、所属内容在回收站里）；能编辑为 <see langword="null"/>。</summary>
    public string? Blocked { get; init; }

    /// <summary>前台这条评论的完整网址（「固定链接：」，已批准且内容已发布时才有）。</summary>
    public string? Permalink { get; init; }

    /// <summary>所属内容的标题（「回应给：」）。</summary>
    public string ContentTitle { get; init; } = "";

    /// <summary>所属内容的编辑页（能编辑那条内容时才有）。</summary>
    public string? ContentEditUrl { get; init; }

    /// <summary>提交时间（站点时区，库里的值）。</summary>
    public DateTime Submitted { get; init; }

    /// <summary>上级评论的作者名；顶级评论为 <see langword="null"/>。</summary>
    public string? ParentName { get; init; }

    /// <summary>上级评论在前台的地址（已批准且内容已发布时才有）。</summary>
    public string? ParentUrl { get; init; }

    /// <summary>「上级评论」下拉的候选（不含「无（顶级评论）」）。</summary>
    public IReadOnlyList<CommentEditParent> Parents { get; init; } = [];

    /// <summary>能换上级评论（「讨论」设置开着嵌套，<c>ThreadDepth</c> &gt; 1）：关着时同 WordPress 不画「编辑」和下拉，「回复给：」那一行照旧。</summary>
    public bool CanChangeParent { get; init; } = true;

    /// <summary>「移动至回收站」做完回到的地址。</summary>
    public string ReturnUrl { get; init; } = "/admin/comments";

    /// <summary>汇总错误。</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>逐字段错误（表单字段名 → 一句话）。</summary>
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>审核确认页（WordPress comment.php?action=approve|trash|spam|delete&amp;c=ID，审核通知邮件里的「批准：」「移至回收站：」「标记为垃圾评论：」）的数据。</summary>
public sealed record CommentModerateModel
{
    /// <summary>评论。</summary>
    public required Comment Comment { get; init; }

    /// <summary>
    /// 主按钮提交的动作：<c>approve</c> / <c>trash</c> / <c>spam</c> / <c>delete</c>（也是动作端点认的动作名）。
    /// 同 wp_delete_comment()：不在回收站、也不是垃圾的评论要 <c>delete</c> 时这里是 <c>trash</c>（只移到回收站）。
    /// </summary>
    public required string Action { get; init; }

    /// <summary>「注意：」后面那句（「您正在批准以下评论：」）。</summary>
    public required string Caution { get; init; }

    /// <summary>主按钮（「批准评论」）。</summary>
    public required string Button { get; init; }

    /// <summary>评论眼下不是待审时的那句（「此评论当前已获准。」）；待审为 <see langword="null"/>。</summary>
    public string? Current { get; init; }

    /// <summary>不能审核时整页只显示的一句话（所属内容在回收站里）；能审核为 <see langword="null"/>。</summary>
    public string? Blocked { get; init; }

    /// <summary>作者（访客没填名字是「匿名」）。</summary>
    public string AuthorName { get; init; } = "";

    /// <summary>作者邮箱；没有为 <see langword="null"/>（这一行不出）。</summary>
    public string? AuthorEmail { get; init; }

    /// <summary>作者网址；没有为 <see langword="null"/>（这一行不出）。</summary>
    public string? AuthorUrl { get; init; }

    /// <summary>所属内容的标题（「回复至」）。</summary>
    public string ContentTitle { get; init; } = "";

    /// <summary>所属内容的编辑页（能编辑那条内容时才有）。</summary>
    public string? ContentEditUrl { get; init; }

    /// <summary>上级评论的作者名（「回复给 某某。」）；顶级评论为 <see langword="null"/>。</summary>
    public string? ParentName { get; init; }

    /// <summary>上级评论在前台的地址（内容已发布时才有）。</summary>
    public string? ParentUrl { get; init; }

    /// <summary>「提交在」（WordPress 简体中文的 Y-m-d ag:i）。</summary>
    public string Submitted { get; init; } = "";

    /// <summary>前台这条评论的完整网址（已批准且内容已发布时，「提交在」链到它）。</summary>
    public string? Permalink { get; init; }

    /// <summary>做完回到的地址（照 WordPress 的 noredir：批准回到这篇内容的评论列表，其余回到评论列表）。</summary>
    public string ReturnUrl { get; init; } = "/admin/comments";

    /// <summary>要做的和眼下的状态一样（再批准一次已批准的）：同 WordPress 直接回到 <c>edit-comments.php?same=ID</c>；否则为 <see langword="null"/>。</summary>
    public string? SameUrl { get; init; }
}

/// <summary>保存的结果。</summary>
public abstract record CommentEditOutcome
{
    /// <summary>存好了：跳回点进来的那一页（WordPress 的 <c>referredby</c> + <c>#comment-{id}</c>）。</summary>
    /// <param name="Comment">保存后的评论。</param>
    /// <param name="RedirectUrl">跳转地址。</param>
    public sealed record Saved(Comment Comment, string RedirectUrl) : CommentEditOutcome;

    /// <summary>没通过：回到页面列出原因。</summary>
    /// <param name="Errors">汇总错误。</param>
    /// <param name="FieldErrors">逐字段错误。</param>
    public sealed record Invalid(IReadOnlyList<string> Errors, IReadOnlyDictionary<string, string> FieldErrors) : CommentEditOutcome;
}

/// <summary>
/// 组装编辑评论页（照 WordPress comment.php?action=editcomment 与 edit-form-comment.php）：作者三项、正文、状态、提交于、回应给、回复给（上级评论的候选照
/// WordPress：同一篇内容下最近 100 条，已批准的评论只能挂在已批准的下面，不含自己和自己的回复，连同回复超过「讨论」设置嵌套层数的不列），以及「移动至回收站」回到哪里。
/// 保存照 edit_comment()：年月日时分和打开时不一样才改提交时间（秒取原来的），上级评论变了才按 WordPress 的规则核对（含嵌套关着不能换、换过去会超过层数）；
/// 访客评论的名字 / 邮箱 / 网址先在这里逐项核对，其余交给 <see cref="ICommentStore.SaveAsync"/>。comment.php 的另一种页面——审核确认页
/// （approve / trash / spam / delete）——见 <see cref="LoadModerateAsync"/>。请求作用域。
/// </summary>
/// <param name="comments">评论存储。</param>
/// <param name="contents">内容存储。</param>
/// <param name="types">内容类型注册表。</param>
/// <param name="permalinks">永久链接。</param>
/// <param name="authorizer">内容授权（「回应给」能不能链到编辑页）。</param>
/// <param name="clock">站点时区。</param>
/// <param name="site">站点信息（前台地址写成完整网址）。</param>
/// <param name="options">站点选项（「讨论」设置的嵌套层数）。</param>
/// <param name="translator">翻译器。</param>
public sealed partial class CommentEditService(
    ICommentStore comments,
    IContentStore contents,
    IContentTypeRegistry types,
    IPermalinkRouter permalinks,
    IContentAuthorizer authorizer,
    AdminClock clock,
    ISiteInfo site,
    ISiteOptions options,
    IStringLocalizer translator)
{
    /// <summary>无法换上级：嵌套关着（WordPress 原话）。</summary>
    public static readonly string ThreadingDisabledMessage = I18n.Mark("CommentEdit.TheCommentSParentCannotBeChangedBecauseThreadedComments");

    /// <summary>无法换上级：连同回复会超过嵌套层数（WordPress 原话）。</summary>
    public static readonly string TooDeepMessage = I18n.Mark("CommentEdit.ThisCommentCannotBeMovedHereBecauseItOrIts");

    /// <summary>「上级评论」最多列多少条（WordPress 同样只取最近 100 条）。</summary>
    public const int ParentLimit = 100;

    private const string ListPath = "/admin/comments";

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>选项里摘要的字数（WordPress 简体中文的 comment_excerpt_length 是 20，按字计）。</summary>
    private const int ExcerptLength = 20;

    /// <summary>评论在回收站里时整页的那句话（WordPress 原话）。</summary>
    public static readonly string TrashedMessage = I18n.Mark("CommentEdit.TheCommentIsInTheTrashRestoreItFromThe");

    /// <summary>所属内容在回收站里时整页的那句话（WordPress 原话）。</summary>
    public static readonly string ContentTrashedMessage = I18n.Mark("CommentEdit.YouCannotEditThisCommentBecauseThePostItIs");

    /// <summary>页面上能选的三种状态（WordPress 的 1 / 0 / spam）。</summary>
    public static IReadOnlyList<(string Value, string Label)> Statuses { get; } =
        [(CommentStatus.Approved, I18n.Mark("CommentEdit.Approved")), (CommentStatus.Pending, I18n.Mark("Format.PendingReview")), (CommentStatus.Spam, I18n.Mark("CommentEdit.Spam"))];

    /// <summary>打开页面：读评论，组装页面数据。</summary>
    /// <param name="id">评论 ID。</param>
    /// <param name="principal">当前用户。</param>
    /// <param name="referredBy">从哪一页点进来的（已核对过是后台本站地址）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据；评论不存在为 <see langword="null"/>。</returns>
    public async Task<CommentEditModel?> LoadAsync(long id, ClaimsPrincipal principal, string? referredBy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var comment = await comments.GetAsync(id, cancellationToken);
        if (comment is null)
        {
            return null;
        }

        return await BuildAsync(comment, FromComment(comment) with { ReferredBy = referredBy }, principal, [], Empty, cancellationToken);
    }

    /// <summary>
    /// 审核确认页（comment.php 的 approve / trash / spam / delete）：「注意：」一句、评论眼下不是待审时「此评论当前……」一句、
    /// 作者 / 邮箱 / 网址 / 回复至 / 提交在 / 评论一张表，主按钮提交到评论动作端点（不在回收站、也不是垃圾的评论「删除」照 wp_delete_comment() 只移到回收站）。
    /// 要做的和眼下的状态一样时给 <see cref="CommentModerateModel.SameUrl"/>。
    /// </summary>
    /// <param name="id">评论 ID。</param>
    /// <param name="action">要做的。</param>
    /// <param name="principal">当前用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据；评论不存在或动作不认识为 <see langword="null"/>。</returns>
    public async Task<CommentModerateModel?> LoadModerateAsync(long id, string? action, ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        (string Caution, string Button, string? Target)? texts = action switch
        {
            CommentListService.Actions.Approve => (translator["CommentEdit.YouAreAboutToApproveTheFollowingComments"].Value, translator["CommentEdit.ApproveComment"].Value, CommentStatus.Approved),
            CommentListService.Actions.Trash => (translator["CommentEdit.YouAreAboutToMoveTheFollowingCommentsToThe"].Value, translator["CommentEdit.MoveToTrash"].Value, CommentStatus.Trashed),
            CommentListService.Actions.Spam => (translator["CommentEdit.YouAreAboutToMarkTheFollowingCommentsAsSpam"].Value, translator["CommentEdit.MarkAsSpam"].Value, CommentStatus.Spam),
            CommentListService.Actions.Delete => (translator["CommentEdit.YouAreAboutToDeleteTheFollowingComments"].Value, translator["CommentEdit.DeleteCommentPermanently"].Value, null),
            _ => null,
        };
        if (texts is not { } chosen || await comments.GetAsync(id, cancellationToken) is not { } comment)
        {
            return null;
        }

        var content = await contents.GetAsync(comment.ContentId, cancellationToken);
        var type = content is null ? null : types.Find(content.Type);
        var contentUrl = await ViewUrlAsync(content, type, principal, cancellationToken);
        var parent = comment.ParentId is { } parentId ? await comments.GetAsync(parentId, cancellationToken) : null;
        var canEdit = content is not null && type is { ShowInAdmin: true } && await authorizer.CanAsync(principal, ContentOperation.Edit, content, cancellationToken);
        var key = comment.Id.ToString(CultureInfo.InvariantCulture);
        // 同 deletecomment 调的 wp_delete_comment()（不带 $force_delete）：不在回收站、也不是垃圾的评论只移到回收站，
        // 页面照旧是「您将删除以下评论：」与「永久删除评论」，主按钮提交的是 trash
        var submit = action == CommentListService.Actions.Delete && !CommentStatus.CanPermanentlyDelete(comment.Status)
            ? CommentListService.Actions.Trash
            : action!;
        return new CommentModerateModel
        {
            Comment = comment,
            Action = submit,
            Caution = chosen.Caution,
            Button = chosen.Button,
            Current = comment.Status switch
            {
                CommentStatus.Approved => translator["CommentEdit.ThisCommentIsCurrentlyApproved"].Value,
                CommentStatus.Spam => translator["CommentEdit.ThisCommentIsCurrentlyMarkedAsSpam"].Value,
                CommentStatus.Trashed => translator["CommentEdit.ThisCommentIsCurrentlyInTheTrash"].Value,
                _ => null,
            },
            // 同 comment.php 开头：内容在回收站里的评论不能动
            Blocked = content?.Status == ContentStatus.Trashed ? translator[ContentTrashedMessage].Value : null,
            AuthorName = AuthorOf(comment, translator),
            AuthorEmail = comment.AuthorEmail is { Length: > 0 } email ? email : null,
            AuthorUrl = comment.AuthorUrl is { Length: > 0 } url ? url : null,
            ContentTitle = content is null ? "" : string.IsNullOrEmpty(content.Title) ? translator["CommentEdit.NoTitle"].Value : content.Title,
            ContentEditUrl = canEdit ? AdminPaths.ContentEdit(content!.Type, content.Id) : null,
            ParentName = parent is null ? null : AuthorOf(parent, translator),
            ParentUrl = parent is null ? null : Link(contentUrl, parent),
            // WordPress 简体中文：%1$s %2$s，日期 Y-m-d、时间 ag:i（「2026-10-26 上午9:05」）
            Submitted = clock.Write(comment.CreatedAt, "yyyy-MM-dd") + " " + clock.Write(comment.CreatedAt, "tth:mm"),
            Permalink = comment.Status == CommentStatus.Approved ? Link(contentUrl, comment) : null,
            ReturnUrl = action == CommentListService.Actions.Approve ? ListPath + "?content=" + comment.ContentId.ToString(CultureInfo.InvariantCulture) : ListPath,
            SameUrl = chosen.Target == comment.Status ? ListPath + "?same=" + key : null,
        };
    }

    /// <summary>保存没通过：用用户填的值重新组装页面。</summary>
    /// <param name="comment">正在编辑的评论。</param>
    /// <param name="input">表单值。</param>
    /// <param name="principal">当前用户。</param>
    /// <param name="invalid">没通过的原因。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public Task<CommentEditModel> RebuildAsync(Comment comment, CommentEditInput input, ClaimsPrincipal principal, CommentEditOutcome.Invalid invalid, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invalid);
        return BuildAsync(comment, input, principal, invalid.Errors, invalid.FieldErrors, cancellationToken);
    }

    /// <summary>解析表单。</summary>
    /// <param name="form">提交的表单。</param>
    /// <param name="comment">正在编辑的评论（登录用户的评论作者三项取原值）。</param>
    /// <returns>表单值。</returns>
    public static CommentEditInput Parse(IFormCollection form, Comment comment)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(comment);
        var status = Raw(form, "status");
        return new CommentEditInput
        {
            AuthorName = comment.UserId is null ? Raw(form, "authorName") : comment.AuthorName,
            AuthorEmail = comment.UserId is null ? Raw(form, "authorEmail") : comment.AuthorEmail ?? "",
            AuthorUrl = comment.UserId is null ? Raw(form, "authorUrl") : comment.AuthorUrl ?? "",
            Content = Raw(form, "content"),
            // 只认页面上的三种；别的（伪造的 trashed）当没改
            Status = Statuses.Any(s => s.Value == status) ? status : comment.Status,
            Year = Raw(form, "aa").Trim(),
            Month = Raw(form, "mm").Trim(),
            Day = Raw(form, "jj").Trim(),
            Hour = Raw(form, "hh").Trim(),
            Minute = Raw(form, "mn").Trim(),
            // 嵌套关着时页面不画上级下拉（同 WordPress 不提交 comment_parent）：没有这一项就是不改
            ParentId = !form.ContainsKey("parent")
                ? comment.ParentId ?? 0
                : long.TryParse(Raw(form, "parent"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parent) && parent > 0 ? parent : 0,
            Version = int.TryParse(Raw(form, "version"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) ? version : comment.Version,
            ReferredBy = AdminPaths.Local(Raw(form, "referredby")),
        };
    }

    /// <summary>
    /// 保存（WordPress edit_comment()）：年月日时分有一项和打开时不同才改提交时间；上级评论变了才核对（不能是自己、要在同一篇下、不能是垃圾或回收站里的、
    /// 已批准的评论只能挂在已批准的下面、不能挂到自己的回复下面）；访客评论逐项核对名字、邮箱、网址；其余（正文清洗、否决）交给评论存储。
    /// </summary>
    /// <param name="comment">正在编辑的评论（打开页面时读到的）。</param>
    /// <param name="input">表单值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<CommentEditOutcome> SaveAsync(Comment comment, CommentEditInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(comment);
        ArgumentNullException.ThrowIfNull(input);
        var errors = new List<string>();
        var fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        var content = await contents.GetAsync(comment.ContentId, cancellationToken);
        if (BlockedBy(comment, content, translator) is { } blocked)
        {
            return new CommentEditOutcome.Invalid([blocked], fieldErrors);
        }

        if (comment.UserId is null)
        {
            if (input.AuthorName.Trim().Length == 0)
            {
                fieldErrors["authorName"] = translator["CommentEdit.EnterADisplayName"].Value;
            }

            var email = input.AuthorEmail.Trim();
            if (email.Length == 0)
            {
                fieldErrors["authorEmail"] = translator["CommentEdit.EnterAnEmailAddress"].Value;
            }
            else if (!MailAddress.TryCreate(email, out var address) || address.Address != email)
            {
                fieldErrors["authorEmail"] = translator["CommentEdit.TheEmailAddressIsInvalid"].Value;
            }

            if (!WebsiteUrl.TryNormalize(input.AuthorUrl, out _, out var urlError))
            {
                fieldErrors["authorUrl"] = translator["MediaAction.Label", (urlError) ?? string.Empty].Value;
            }
        }

        if (input.Content.Trim().Length == 0)
        {
            fieldErrors["content"] = translator["CommentAction.PleaseEnterYourCommentText"].Value;
        }

        // 提交于：照 edit_comment()，hidden_aa 等与 aa 等有一项不同才算改了；日 > 31 按 31、时 > 23 减 24、分 > 59 减 60，秒取原来的
        var local = clock.Local(comment.CreatedAt).DateTime;
        DateTimeOffset? createdAt = null;
        if (DateEdited(input, local))
        {
            createdAt = ParseDate(input, local);
            if (createdAt is null)
            {
                fieldErrors["date"] = translator["CommentEdit.TheSubmittedTimeIsInvalid"].Value;
            }
        }

        long? parentId = input.ParentId == 0 ? null : input.ParentId;
        if (parentId is { } newParent && newParent != comment.ParentId && await ParentErrorAsync(comment, newParent, input.Status, cancellationToken) is { } parentError)
        {
            errors.Add(parentError);
        }

        if (errors.Count > 0 || fieldErrors.Count > 0)
        {
            return new CommentEditOutcome.Invalid(errors, fieldErrors);
        }

        var draft = comment.ToDraft() with
        {
            Version = input.Version,
            Body = input.Content,
            Status = input.Status,
            ParentId = parentId,
            CreatedAt = createdAt,
            Origin = CommentChangeOrigin.Manual,
        };
        if (comment.UserId is null)
        {
            draft = draft with { AuthorName = input.AuthorName, AuthorEmail = input.AuthorEmail, AuthorUrl = input.AuthorUrl };
        }

        try
        {
            var result = await comments.SaveAsync(draft, cancellationToken);
            if (result.Vetoed || result.Comment is null)
            {
                return new CommentEditOutcome.Invalid(result.Messages.Count > 0 ? [.. result.Messages.Select(Sentence)] : [translator["CommentAction.NothingWasUpdated"].Value], fieldErrors);
            }

            return new CommentEditOutcome.Saved(result.Comment, RedirectUrl(result.Comment, input.ReferredBy));
        }
        catch (ContentConflictException)
        {
            return new CommentEditOutcome.Invalid([translator["CommentEdit.ThisCommentWasJustChangedBySomeoneElseReopenIt"].Value], fieldErrors);
        }
        catch (ContentNotFoundException)
        {
            return new CommentEditOutcome.Invalid([translator["CommentAction.ThisCommentNoLongerExists"].Value], fieldErrors);
        }
        catch (ContentException exception)
        {
            return new CommentEditOutcome.Invalid([Sentence(exception.Message)], fieldErrors);
        }
    }

    /// <summary>更新后跳到哪里（WordPress：referredby，没有就是这篇内容的评论列表，后面接 <c>#comment-{id}</c>）。地址里上一次批量操作的提示参数去掉。</summary>
    /// <param name="comment">评论。</param>
    /// <param name="referredBy">从哪一页点进来的。</param>
    /// <returns>地址。</returns>
    public static string RedirectUrl(Comment comment, string? referredBy)
    {
        ArgumentNullException.ThrowIfNull(comment);
        return ReturnUrl(comment, referredBy) + "#comment-" + comment.Id.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>WordPress「发布」框的日期写法（Y 年 n 月 j 日 H:i）。</summary>
    /// <param name="translator">翻译器（格式串按语言出）。</param>
    /// <param name="local">站点时区的时刻。</param>
    /// <returns>文字。</returns>
    public static string Stamp(IStringLocalizer translator, DateTime local)
    {
        ArgumentNullException.ThrowIfNull(translator);
        return local.ToString(translator["ContentEdit.MMMDYyyyHHMm"].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>评论或所属内容在回收站里时不能编辑（WordPress comment.php 的两句话）。</summary>
    private static string? BlockedBy(Comment comment, Content? content, IStringLocalizer translator) =>
        comment.Status == CommentStatus.Trashed ? translator[TrashedMessage].Value : content?.Status == ContentStatus.Trashed ? translator[ContentTrashedMessage].Value : null;

    private static string ReturnUrl(Comment comment, string? referredBy)
    {
        if (AdminPaths.Local(referredBy) is not { } local)
        {
            return ListPath + "?content=" + comment.ContentId.ToString(CultureInfo.InvariantCulture);
        }

        var fragment = local.IndexOf('#', StringComparison.Ordinal);
        var query = ListQuery.Parse(fragment < 0 ? local : local[..fragment]);
        foreach (var key in CommentListService.NoticeKeys)
        {
            query = ListQuery.Parse(query.With(key, null, resetPage: false));
        }

        return query.ToString();
    }

    private async Task<CommentEditModel> BuildAsync(Comment comment, CommentEditInput input, ClaimsPrincipal principal, IReadOnlyList<string> errors, IReadOnlyDictionary<string, string> fieldErrors, CancellationToken cancellationToken)
    {
        var content = await contents.GetAsync(comment.ContentId, cancellationToken);
        var type = content is null ? null : types.Find(content.Type);
        // 同 get_comment_link()：完整网址
        var contentUrl = await ViewUrlAsync(content, type, principal, cancellationToken);
        var parent = comment.ParentId is { } parentId ? await comments.GetAsync(parentId, cancellationToken) : null;
        var canEdit = content is not null && type is { ShowInAdmin: true } && await authorizer.CanAsync(principal, ContentOperation.Edit, content, cancellationToken);
        var depth = await ThreadDepthAsync(cancellationToken);
        return new CommentEditModel
        {
            Comment = comment,
            Input = input,
            Blocked = BlockedBy(comment, content, translator),
            Permalink = comment.Status == CommentStatus.Approved ? Link(contentUrl, comment) : null,
            ContentTitle = content is null ? "" : string.IsNullOrEmpty(content.Title) ? translator["CommentEdit.NoTitle"].Value : content.Title,
            ContentEditUrl = canEdit ? AdminPaths.ContentEdit(content!.Type, content.Id) : null,
            Submitted = clock.Local(comment.CreatedAt).DateTime,
            ParentName = parent is null ? null : AuthorOf(parent, translator),
            ParentUrl = parent is { Status: CommentStatus.Approved } ? Link(contentUrl, parent) : null,
            Parents = depth > 1 ? await ParentsAsync(comment, parent, depth, cancellationToken) : [],
            CanChangeParent = depth > 1,
            ReturnUrl = ReturnUrl(comment, input.ReferredBy),
            Errors = errors,
            FieldErrors = fieldErrors,
        };
    }

    private async Task<string?> ViewUrlAsync(Content? content, ContentTypeDefinition? type, ClaimsPrincipal principal, CancellationToken cancellationToken) =>
        content is not null && await CommentContentAccess.CanViewAsync(content, type, principal, authorizer, cancellationToken) &&
        permalinks.PermalinkFor(content) is { } path ? site.Current.PublicAbsolute(path) : null;

    /// <summary>
    /// 「上级评论」的候选（照 edit-form-comment.php）：同一篇内容下按时间取最近 100 条再按先后排，已批准的评论只列已批准的，待审 / 垃圾的另列待审的；
    /// 去掉自己和自己的回复（回复跟着它一起挪）；候选的层数加上这条评论连同回复的高度超过「讨论」设置的嵌套层数的不列（层数与高度都只在这 100 条里数，同 WordPress）；
    /// 现在的上级不在里面（比如已被标为垃圾）时补在最后。
    /// </summary>
    private async Task<IReadOnlyList<CommentEditParent>> ParentsAsync(Comment comment, Comment? parent, int maxDepth, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> statuses = comment.Status == CommentStatus.Approved ? [CommentStatus.Approved] : [CommentStatus.Approved, CommentStatus.Pending];
        var page = await comments.QueryAsync(new CommentQuery { ContentId = comment.ContentId, Statuses = statuses, Order = CommentOrder.NewestFirst, PageSize = ParentLimit }, cancellationToken);
        var items = page.Items.Reverse().ToList();
        var byId = items.ToDictionary(static c => c.Id);
        var children = items.Where(static c => c.ParentId is not null).ToLookup(static c => c.ParentId!.Value);
        // 一层一层往下走：走到的都是自己的回复，走了几层就是这棵子树的高度
        var excluded = new HashSet<long> { comment.Id };
        var height = 1;
        var level = new List<long> { comment.Id };
        while (true)
        {
            level = [.. level.SelectMany(id => children[id]).Select(static c => c.Id).Where(excluded.Add)];
            if (level.Count == 0)
            {
                break;
            }

            height++;
        }

        // 候选自己的层数：顺着上级往上数（只数这 100 条里的；防成环）
        int DepthOf(Comment candidate)
        {
            var depth = 1;
            var seen = new HashSet<long> { candidate.Id };
            for (var up = candidate.ParentId; up is { } id && byId.TryGetValue(id, out var ancestor) && seen.Add(id); up = ancestor.ParentId)
            {
                depth++;
            }

            return depth;
        }

        var options = items.Where(c => !excluded.Contains(c.Id) && DepthOf(c) + height <= maxDepth).Select(c => Option(c, translator)).ToList();
        if (parent is not null && options.All(o => o.Id != parent.Id))
        {
            options.Add(Option(parent, translator));
        }

        return options;
    }

    /// <summary>「讨论」设置的嵌套层数（1 为不嵌套）。</summary>
    private async Task<int> ThreadDepthAsync(CancellationToken cancellationToken) =>
        CommentRules.ThreadDepth(await options.DiscussionAsync(cancellationToken));

    /// <summary>新的上级评论不行的原因（WordPress edit_comment() 的几句话）；可以为 <see langword="null"/>。</summary>
    private async Task<string?> ParentErrorAsync(Comment comment, long parentId, string status, CancellationToken cancellationToken)
    {
        var maxDepth = await ThreadDepthAsync(cancellationToken);
        if (maxDepth <= 1)
        {
            return translator[ThreadingDisabledMessage].Value;
        }

        if (parentId == comment.Id)
        {
            return translator["CommentEdit.ACommentCannotBeAReplyToItself"].Value;
        }

        var parent = await comments.GetAsync(parentId, cancellationToken);
        if (parent is null || parent.ContentId != comment.ContentId || parent.Status is CommentStatus.Spam or CommentStatus.Trashed
            || (status == CommentStatus.Approved && parent.Status != CommentStatus.Approved))
        {
            return translator["CommentEdit.InvalidParentComment"].Value;
        }

        // 顺着新上级往上走，碰到自己就是挂到了自己的回复下面（会成环）；走了几层就是新上级的层数
        var seen = new HashSet<long> { parent.Id };
        var ancestor = parent;
        var parentDepth = 1;
        while (ancestor.ParentId is { } up)
        {
            if (up == comment.Id)
            {
                return translator["CommentEdit.ACommentCannotBeAReplyToOneOfIts"].Value;
            }

            if (!seen.Add(up) || await comments.GetAsync(up, cancellationToken) is not { } next)
            {
                break;
            }

            parentDepth++;
            ancestor = next;
        }

        // 回复跟着它一起挪，整棵子树都要在层数以内：一层一层量子树的高度（各种状态的回复都算，同 WordPress 的 status=any），放不下就停
        return parentDepth + await SubtreeHeightAsync(comment, maxDepth - parentDepth, cancellationToken) > maxDepth ? translator[TooDeepMessage].Value : null;
    }

    /// <summary>
    /// 这条评论连同回复的高度（只有自己为 1），量到超过 <paramref name="limit"/> 就停（数据里有环也停得下来）。
    /// 评论查询一次只能按一个上级筛，所以把这篇内容下的评论按页读出来，在内存里一层一层往下走。
    /// </summary>
    private async Task<int> SubtreeHeightAsync(Comment comment, int limit, CancellationToken cancellationToken)
    {
        var all = new List<Comment>();
        for (var page = 1; ; page++)
        {
            var batch = await comments.QueryAsync(new CommentQuery { ContentId = comment.ContentId, Page = page, PageSize = CommentQuery.MaxPageSize }, cancellationToken);
            all.AddRange(batch.Items);
            if (batch.Items.Count == 0 || page >= batch.TotalPages)
            {
                break;
            }
        }

        var children = all.Where(static c => c.ParentId is not null).ToLookup(static c => c.ParentId!.Value);
        var height = 1;
        var level = new List<long> { comment.Id };
        while (level.Count > 0 && height <= limit)
        {
            level = [.. level.SelectMany(id => children[id]).Select(static c => c.Id)];
            if (level.Count > 0)
            {
                height++;
            }
        }

        return height;
    }

    private static CommentEditParent Option(Comment comment, IStringLocalizer translator)
    {
        var author = AuthorOf(comment, translator);
        return new CommentEditParent(comment.Id, author, author + ": " + Excerpt(comment.Body));
    }

    /// <summary>作者名；访客没填名字时同 WordPress 的「匿名」。</summary>
    private static string AuthorOf(Comment comment, IStringLocalizer translator) => comment.AuthorName.Length > 0 ? comment.AuthorName : translator["CommentEdit.Anonymous"].Value;

    /// <summary>摘要（WordPress get_comment_excerpt：去标签、空白并成一个空格，按字取前 20 个，多了接「…」）。</summary>
    /// <param name="body">评论正文（受限 HTML）。</param>
    /// <returns>摘要。</returns>
    public static string Excerpt(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var text = WebUtility.HtmlDecode(TagPattern().Replace(body.Replace('\n', ' ').Replace('\r', ' '), ""));
        text = SpacePattern().Replace(text, " ").Trim(' ');
        var runes = text.EnumerateRunes().ToList();
        if (runes.Count <= ExcerptLength)
        {
            return text;
        }

        var builder = new StringBuilder();
        foreach (var rune in runes.Take(ExcerptLength))
        {
            builder.Append(rune.ToString());
        }

        return builder.Append('…').ToString();
    }

    private static string? Link(string? contentUrl, Comment comment) => contentUrl is null ? null : contentUrl + "#comment-" + comment.Id.ToString(CultureInfo.InvariantCulture);

    private CommentEditInput FromComment(Comment comment)
    {
        var local = clock.Local(comment.CreatedAt).DateTime;
        var i = CultureInfo.InvariantCulture;
        return new CommentEditInput
        {
            AuthorName = comment.AuthorName,
            AuthorEmail = comment.AuthorEmail ?? "",
            AuthorUrl = comment.AuthorUrl ?? "",
            Content = comment.Body,
            Status = comment.Status,
            Year = local.ToString("yyyy", i),
            Month = local.ToString("MM", i),
            Day = local.ToString("dd", i),
            Hour = local.ToString("HH", i),
            Minute = local.ToString("mm", i),
            ParentId = comment.ParentId ?? 0,
            Version = comment.Version,
        };
    }

    /// <summary>年月日时分有一项和库里的不同（同 WordPress 逐项比 hidden_aa 等；比的是数值，「7」与「07」算一样）。表单里没有这五项（都空）算没改。</summary>
    private static bool DateEdited(CommentEditInput input, DateTime local) =>
        (input.Year + input.Month + input.Day + input.Hour + input.Minute).Length > 0
        && !(Same(input.Year, local.Year) && Same(input.Month, local.Month) && Same(input.Day, local.Day) && Same(input.Hour, local.Hour) && Same(input.Minute, local.Minute));

    private static bool Same(string text, int value) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number == value;

    /// <summary>照 edit_comment() 拼新的提交时间（站点时区）；拼不成合法时刻为 <see langword="null"/>。</summary>
    private DateTimeOffset? ParseDate(CommentEditInput input, DateTime original)
    {
        static int Part(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : -1;
        var (year, month, day, hour, minute) = (Part(input.Year), Part(input.Month), Part(input.Day), Part(input.Hour), Part(input.Minute));
        day = day > 31 ? 31 : day;
        hour = hour > 23 ? hour - 24 : hour;
        minute = minute > 59 ? minute - 60 : minute;
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour is < 0 or > 23 || minute is < 0 or > 59)
        {
            return null;
        }

        var local = new DateTime(year, month, day, hour, minute, original.Second, DateTimeKind.Unspecified);
        if (clock.Zone.IsInvalidTime(local))
        {
            return null;
        }

        return new DateTimeOffset(local, clock.Zone.GetUtcOffset(local));
    }

    /// <summary>存储的原因没有句号时补上（页面上的错误一律是整句）。</summary>
    private static string Sentence(string message) => message.EndsWith('。') ? message : message + "。"; // i18n: ignore（只是给存储给的原因补个句号，不是界面文案）

    private static string Raw(IFormCollection form, string key) => form.TryGetValue(key, out var values) && values.Count > 0 ? values[^1] ?? "" : "";

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex TagPattern();

    [GeneratedRegex("[\n\r\t ]+")]
    private static partial Regex SpacePattern();
}
