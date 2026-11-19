using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Routing;
using NetPress.UI;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>评论页的状态标签页。</summary>
/// <param name="Key">查询串里的值；「全部」为空。</param>
/// <param name="Label">显示名。</param>
/// <param name="Count">条数。</param>
/// <param name="Url">地址。</param>
/// <param name="IsCurrent">是否当前。</param>
/// <param name="Alert">计数用警示色（待审有积压时）。</param>
public sealed record CommentStatusTab(string? Key, string Label, int Count, string Url, bool IsCurrent, bool Alert);

/// <summary>
/// 一条评论的行操作（提交到动作端点的按钮）。有脚本时由 npui.js 就地完成（照 WordPress wp-lists.js）：
/// <see cref="Kind"/> 为 <c>dim</c> 的（「全部」视图里的批准 / 驳回）底色闪一下、行换状态；<c>remove</c> 的行先上底色再淡出，
/// 移到回收站 / 标为垃圾的在原处留一行「撤销」。
/// </summary>
/// <param name="Action">表单里 <c>action</c> 的值。</param>
/// <param name="Label">按钮文字。</param>
/// <param name="Class">按钮上的状态类（<c>is-success</c> / <c>is-danger</c>）。</param>
/// <param name="Confirm">需要确认时的一句话。</param>
public sealed record CommentRowAction(string Action, string Label, string? Class = null, string? Confirm = null)
{
    /// <summary>WordPress 行操作的类名：approve / unapprove / spam / unspam / trash / untrash / delete。</summary>
    public string Key { get; init; } = "";

    /// <summary>就地完成的方式：<c>dim</c>（行换状态）或 <c>remove</c>（行淡出）。</summary>
    public string Kind { get; init; } = "remove";

    /// <summary>行的底色：<c>dim</c>（#e7e7d3）、<c>delete</c>（#faafaa）、<c>restore</c>（#66cc66），取值在令牌 <c>--npa-flash-*</c>。</summary>
    public string Flash { get; init; } = "delete";

    /// <summary>做完在原处留的撤销行：<c>trash</c> / <c>spam</c>；没有为 <see langword="null"/>。</summary>
    public string? Undo { get; init; }

    /// <summary>读屏名（「批准此评论」）。</summary>
    public string? AriaLabel { get; init; }
}

/// <summary>评论表格的一行。</summary>
public sealed record CommentListRow
{
    /// <summary>评论。</summary>
    public required Comment Comment { get; init; }

    /// <summary>作者显示名；访客没填名字时为 <see langword="null"/>。</summary>
    public string? AuthorName { get; init; }

    /// <summary>作者网址（访客填的，或登录用户账户的「站点」）；没有为 <see langword="null"/>。</summary>
    public string? AuthorUrl { get; init; }

    /// <summary>作者网址显示的文字：去掉协议与 www.、末尾的斜杠，超过 50 个字符截断（同 WordPress column_author）。</summary>
    public string? AuthorUrlLabel { get; init; }

    /// <summary>作者邮箱（访客填的，或登录用户的账户邮箱）；没有为 <see langword="null"/>。</summary>
    public string? AuthorEmail { get; init; }

    /// <summary>作者 IP；没记下的（旧评论只有哈希）为 <see langword="null"/>。</summary>
    public string? AuthorIp { get; init; }

    /// <summary>按这个 IP 搜评论的地址（同 WordPress：<c>?s=IP</c>，在「垃圾」视图里留在垃圾里搜）。</summary>
    public string? AuthorIpUrl { get; init; }

    /// <summary>所属内容下已通过的评论数（「回复至」列的评论数气泡）。</summary>
    public int ContentApproved { get; init; }

    /// <summary>所属内容下待审的评论数（气泡右上角的红圈）。</summary>
    public int ContentPending { get; init; }

    /// <summary>只看所属内容下待审评论的地址。</summary>
    public string? ContentPendingUrl { get; init; }

    /// <summary>前台这条评论的地址（已通过且内容已发布时）。</summary>
    public string? CommentUrl { get; init; }

    /// <summary>被回复的那条评论的作者名。</summary>
    public string? ReplyToName { get; init; }

    /// <summary>被回复的那条评论在前台的地址（所属内容已发布时）。</summary>
    public string? ReplyToUrl { get; init; }

    /// <summary>这条评论的编辑页（「编辑」）。</summary>
    public string? EditUrl { get; init; }

    /// <summary>所属内容的标题。</summary>
    public string? ContentTitle { get; init; }

    /// <summary>所属内容的编辑页地址。</summary>
    public string? ContentEditUrl { get; init; }

    /// <summary>所属内容的前台地址。</summary>
    public string? ContentUrl { get; init; }

    /// <summary>「只看这篇」的地址。</summary>
    public required string ContentFilterUrl { get; init; }

    /// <summary>正文是否折叠显示。</summary>
    public bool Clamped { get; init; }

    /// <summary>「展开全文」的地址；不折叠时为 <see langword="null"/>。</summary>
    public string? FullUrl { get; init; }

    /// <summary>是否展开了回复框（没有脚本时的 <c>?reply=</c>）。</summary>
    public bool Replying { get; init; }

    /// <summary>回复框的「回复」入口地址；不能回复（垃圾、回收站）时为 <see langword="null"/>。</summary>
    public string? ReplyUrl { get; init; }

    /// <summary>收起回复框后的地址。</summary>
    public required string CancelUrl { get; init; }

    /// <summary>能就地回复与快速编辑（不在垃圾、回收站里）。</summary>
    public bool Inline { get; init; }

    /// <summary>访客评论（快速编辑时名字与邮箱可改；登录用户的跟着账户走）。</summary>
    public bool IsGuest { get; init; }

    /// <summary>状态标签：文字与色调。</summary>
    public (string Label, NpTone Tone, string? Icon) Status { get; init; }

    /// <summary>行操作（不含「回复」「快速编辑」，它们在第一个之后单独画）。</summary>
    public IReadOnlyList<CommentRowAction> Actions { get; init; } = [];
}

/// <summary>批量操作 / 没有脚本的行操作做完后，标题下面的那条提示（照 WordPress edit-comments.php 的 #moderated）。</summary>
/// <param name="Lines">每一句；带撤销的给出撤销动作（<c>untrash</c> / <c>unspam</c>）。</param>
/// <param name="Ids">撤销要带的评论 ID（逗号分隔）。</param>
public sealed record CommentNotice(IReadOnlyList<(string Text, string? Undo)> Lines, string? Ids);

/// <summary>审核确认页上要做的和评论眼下的状态一样时（WordPress 的 <c>edit-comments.php?same=ID</c>）列表页的一句话与去处。</summary>
/// <param name="Text">一句话（「此条评论已获准过了。」）。</param>
/// <param name="LinkLabel">去处的文字（「编辑评论」「查看回收站」）。</param>
/// <param name="LinkUrl">去处。</param>
public sealed record CommentSameNotice(string Text, string LinkLabel, string LinkUrl);

/// <summary>某一刻的各种计数：标签页（受内容与搜索筛选影响）、全站待审（菜单气泡与管理栏）、当前视图条数。</summary>
/// <param name="All">「全部」= 待审 + 已批准。</param>
/// <param name="Pending">待审。</param>
/// <param name="Approved">已批准。</param>
/// <param name="Spam">垃圾。</param>
/// <param name="Trashed">回收站。</param>
/// <param name="PendingTotal">全站待审（不受筛选影响）。</param>
/// <param name="Total">当前视图（状态 + 筛选）的条数。</param>
public sealed record CommentCounts(int All, int Pending, int Approved, int Spam, int Trashed, int PendingTotal, int Total);

/// <summary>评论审核页（35 P08）的数据。</summary>
public sealed record CommentListModel
{
    /// <summary>当前地址状态（已去掉提示用的参数）。</summary>
    public required ListQuery Query { get; init; }

    /// <summary>当前视图：状态值；「全部」为 <see langword="null"/>。</summary>
    public string? View { get; init; }

    /// <summary>状态标签页。</summary>
    public required IReadOnlyList<CommentStatusTab> Tabs { get; init; }

    /// <summary>行。</summary>
    public required IReadOnlyList<CommentListRow> Rows { get; init; }

    /// <summary>结果页。</summary>
    public required CommentPage Page { get; init; }

    /// <summary>批量操作。</summary>
    public required IReadOnlyList<CommentRowAction> BulkActions { get; init; }

    /// <summary>是否在回收站标签页。</summary>
    public bool InTrash { get; init; }

    /// <summary>按内容筛选时那条内容的标题（芯片上显示）。</summary>
    public string? ContentFilterLabel { get; init; }

    /// <summary>去掉按内容筛选后的地址。</summary>
    public string? ContentFilterRemoveUrl { get; init; }

    /// <summary>清除全部筛选后的地址。</summary>
    public required string ClearUrl { get; init; }

    /// <summary>「提交于」列当前的排序方向：<c>asc</c>（最早的在前）/ <c>desc</c>（缺省，最新的在前）。</summary>
    public string DateSorted { get; init; } = "desc";

    /// <summary>点「提交于」表头切换排序的地址。</summary>
    public string DateSortUrl { get; init; } = "";

    /// <summary>空表时的一句（照 WordPress：回收站「回收站中没有评论。」、待审「尚无评论待审。」、其余「无评论。」）。</summary>
    public string EmptyText { get; init; } = "";

    /// <summary>批量操作做完的提示；没有为 <see langword="null"/>。</summary>
    public CommentNotice? Notice { get; init; }

    /// <summary>审核确认页「不用再做一遍」的提示（<c>?same=ID</c>）；没有为 <see langword="null"/>。</summary>
    public CommentSameNotice? Same { get; init; }

    /// <summary>是否有筛选在生效。</summary>
    public bool IsFiltered => ContentFilterLabel is not null || Query.Search is not null;
}

/// <summary>
/// 组装评论审核页：状态标签页计数（每个状态各取一次总数）、按内容与关键词筛选、作者（登录用户 / 访客）、所属内容标题与前台地址、
/// 按视图与状态给出 WordPress 那样的行操作与批量操作。动作端点就地完成时也用它算计数、重画一行。请求作用域。
/// </summary>
public sealed partial class CommentListService(ICommentStore comments, IContentStore contents, IContentTypeRegistry types, IUserDirectory users, IPermalinkRouter permalinks, IStringLocalizer translator, ICurrentUser currentUser, IContentAuthorizer authorizer)
{
    /// <summary>正文超过这么多字符就折叠成两行。</summary>
    private const int ClampLength = 140;

    /// <summary>查询串里「按提交时间正序」的值。</summary>
    public const string DateOrder = "date";

    /// <summary>批量操作做完后地址里带的提示参数（照 WordPress：approved=2、trashed=1&amp;ids=…；审核确认页不用再做一遍时的 same=ID）。</summary>
    public static readonly IReadOnlyList<string> NoticeKeys = ["approved", "unapproved", "spammed", "unspammed", "trashed", "untrashed", "deleted", "ids", "same"];

    /// <summary>动作端点认的动作 ID。</summary>
    public static class Actions
    {
        /// <summary>批准。</summary>
        public const string Approve = "approve";

        /// <summary>驳回（打回待审）。</summary>
        public const string Pending = "pending";

        /// <summary>标记为垃圾。</summary>
        public const string Spam = "spam";

        /// <summary>不是垃圾评论（回到标为垃圾之前的状态，见 <see cref="RestoreStatus"/>）。</summary>
        public const string Unspam = "unspam";

        /// <summary>移至回收站。</summary>
        public const string Trash = "trash";

        /// <summary>从回收站恢复（回到移进回收站之前的状态，见 <see cref="RestoreStatus"/>）。</summary>
        public const string Untrash = "untrash";

        /// <summary>永久删除。</summary>
        public const string Delete = "delete";

        /// <summary>回复（带 <c>body</c>）。</summary>
        public const string Reply = "reply";

        /// <summary>快速编辑（带 <c>body</c>，访客评论另有 <c>authorName</c> / <c>authorEmail</c> / <c>authorUrl</c>）。</summary>
        public const string Edit = "edit";
    }

    /// <summary>永久删除前的确认话术（NetPress 删评论会连回复一起删，WordPress 是把回复挂到上一层）。</summary>
    public string DeleteConfirm => translator["CommentList.TheRepliesAreDeletedAlongWithIt"].Value;

    /// <summary>某个状态对应的标签文字与色调。</summary>
    /// <param name="status">状态。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>文字、色调与图标。</returns>
    public static (string Label, NpTone Tone, string? Icon) Describe(string status, IStringLocalizer translator) => status switch
    {
        CommentStatus.Approved => (translator["CommentEdit.Approved"].Value, NpTone.Success, null),
        CommentStatus.Pending => (translator["Format.PendingReview"].Value, NpTone.Warning, null),
        CommentStatus.Spam => (translator["CommentEdit.Spam"].Value, NpTone.Danger, null),
        CommentStatus.Trashed => (translator["Format.Trash"].Value, NpTone.Neutral, "trash"),
        _ => (status, NpTone.Neutral, null),
    };

    /// <summary>
    /// 动作做完后评论变成的状态；永久删除为 <see langword="null"/>，不认识的动作抛异常。「恢复」「不是垃圾评论」实际回到哪里由 <see cref="RestoreStatus"/> 定，
    /// 这里给的待审核只是不知道评论时的缺省（同 WordPress 没有 <c>_wp_trash_meta_status</c> 时回到 '0'）。
    /// </summary>
    /// <param name="action">动作。</param>
    /// <returns>新状态。</returns>
    public static string? TargetStatus(string action) => action switch
    {
        Actions.Approve => CommentStatus.Approved,
        Actions.Unspam or Actions.Untrash => CommentStatus.Pending,
        Actions.Pending => CommentStatus.Pending,
        Actions.Spam => CommentStatus.Spam,
        Actions.Trash => CommentStatus.Trashed,
        Actions.Delete => null,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "不认识的评论动作"), // i18n: ignore（只给开发者看的异常）
    };

    /// <summary>
    /// 「恢复」「不是垃圾评论」回到哪个状态（没有脚本的表单提交与脚本就地完成共用这一条，照 wp_untrash_comment / wp_unspam_comment）：
    /// 「撤销」带来的 <c>from.{id}</c> → 评论记着的 <see cref="Comment.StatusBefore"/> → 待审核。回到的不能是正要离开的那个状态；
    /// 评论眼下不在回收站（垃圾）里就原地不动。别的动作返回 <see langword="null"/>，照 <see cref="TargetStatus"/>。
    /// </summary>
    /// <param name="action">动作。</param>
    /// <param name="comment">评论（动作之前读到的）。</param>
    /// <param name="from">表单里的 <c>from.{id}</c>；没有为 <see langword="null"/> 或空串。</param>
    /// <returns>要设成的状态；不是这两个动作为 <see langword="null"/>。</returns>
    public static string? RestoreStatus(string action, Comment comment, string? from)
    {
        ArgumentNullException.ThrowIfNull(comment);
        var leaving = action switch
        {
            Actions.Untrash => CommentStatus.Trashed,
            Actions.Unspam => CommentStatus.Spam,
            _ => null,
        };
        if (leaving is null)
        {
            return null;
        }

        if (comment.Status != leaving)
        {
            return comment.Status;
        }

        if (CommentStatus.IsKnown(from) && from != leaving)
        {
            return from;
        }

        return CommentStatus.IsKnown(comment.StatusBefore) && comment.StatusBefore != leaving ? comment.StatusBefore! : CommentStatus.Pending;
    }

    /// <summary>组装。</summary>
    /// <param name="query">地址状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public async Task<CommentListModel> LoadAsync(ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var notice = Notice(query, translator);
        var same = query.Number("same") is { } sameId && sameId > 0 && await comments.GetAsync(sameId, cancellationToken) is { } sameComment
            ? Same(sameComment, query.Path, translator)
            : null;
        foreach (var key in NoticeKeys)
        {
            if (query.Text(key) is not null)
            {
                query = ListQuery.Parse(query.With(key, null, resetPage: false));
            }
        }

        var contentId = ContentFilter(query);
        var oldestFirst = query.Order == DateOrder;
        var baseQuery = BaseQuery(query);
        var counts = await TabCountsAsync(baseQuery, cancellationToken);
        var current = View(query);
        var tabs = new List<CommentStatusTab>
        {
            new(null, translator["PatternsPanel.All"].Value, counts.All, query.With("status", null), current is null, false),
            new(CommentStatus.Pending, translator["Format.PendingReview"].Value, counts.Pending, query.With("status", CommentStatus.Pending), current == CommentStatus.Pending, counts.Pending > 0),
            new(CommentStatus.Approved, translator["CommentEdit.Approved"].Value, counts.Approved, query.With("status", CommentStatus.Approved), current == CommentStatus.Approved, false),
            new(CommentStatus.Spam, translator["CommentEdit.Spam"].Value, counts.Spam, query.With("status", CommentStatus.Spam), current == CommentStatus.Spam, false),
            new(CommentStatus.Trashed, translator["Format.Trash"].Value, counts.Trashed, query.With("status", CommentStatus.Trashed), current == CommentStatus.Trashed, false),
        };
        var inTrash = current == CommentStatus.Trashed;

        var page = await comments.QueryAsync(baseQuery with
        {
            Statuses = ViewStatuses(current),
            Page = query.Page,
            PageSize = query.PageSize,
        }, cancellationToken);
        var rows = await RowsAsync(page.Items, query, current, cancellationToken);

        string? contentLabel = null;
        if (contentId is { } filtered)
        {
            var content = await contents.GetAsync(filtered, cancellationToken);
            contentLabel = content is null
                ? filtered.ToString(CultureInfo.InvariantCulture)
                : string.IsNullOrEmpty(content.Title) ? translator["CommentEdit.NoTitle"].Value : content.Title;
        }

        return new CommentListModel
        {
            Query = query,
            View = current,
            Tabs = tabs,
            Rows = rows,
            Page = page,
            BulkActions = BulkActions(current, translator),
            InTrash = inTrash,
            ContentFilterLabel = contentLabel,
            ContentFilterRemoveUrl = contentId is null ? null : query.With("content", null),
            ClearUrl = query.Without(["content", "q", "full", "reply"]),
            DateSorted = oldestFirst ? "asc" : "desc",
            DateSortUrl = query.With("order", oldestFirst ? null : DateOrder),
            EmptyText = current switch
            {
                CommentStatus.Trashed => translator["CommentList.ThereAreNoCommentsInTheTrash"].Value,
                CommentStatus.Pending => translator["CommentList.NoCommentsAwaitingModeration"].Value,
                _ => translator["Comments.NoComments"].Value,
            },
            Notice = notice,
            Same = same,
        };
    }

    /// <summary>就地完成一个动作后重画的那一行（回复出来的新评论、快速编辑后的评论）；评论不存在为 <see langword="null"/>。</summary>
    /// <param name="id">评论 ID。</param>
    /// <param name="query">发起动作的那一页的地址状态（决定行操作按哪个视图给）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表格行。</returns>
    public async Task<CommentListRow?> RowAsync(long id, ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (await comments.GetAsync(id, cancellationToken) is not { } comment)
        {
            return null;
        }

        var view = View(query);
        // 新回复在「待审」「垃圾」视图里也按它自己的状态给操作（WordPress 也是插进当前列表、按全部视图的样子画）
        var rows = await RowsAsync([comment], query, ViewStatuses(view).Contains(comment.Status) ? view : null, cancellationToken);
        return rows[0];
    }

    /// <summary>动作做完后的各种计数（标签页按发起页的筛选算）。</summary>
    /// <param name="query">发起动作的那一页的地址状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>计数。</returns>
    public async Task<CommentCounts> CountsAsync(ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var baseQuery = BaseQuery(query);
        var tabs = await TabCountsAsync(baseQuery, cancellationToken);
        var pendingTotal = (await comments.QueryAsync(new CommentQuery { Statuses = [CommentStatus.Pending], PageSize = 1 }, cancellationToken)).Total;
        var total = View(query) switch
        {
            null => tabs.All,
            CommentStatus.Pending => tabs.Pending,
            CommentStatus.Approved => tabs.Approved,
            CommentStatus.Spam => tabs.Spam,
            _ => tabs.Trashed,
        };
        return tabs with { PendingTotal = pendingTotal, Total = total };
    }

    /// <summary>一篇内容下已通过 / 待审的条数（「回复至」列的气泡）。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>两个数。</returns>
    public async Task<(int Approved, int Pending)> TallyAsync(long contentId, CancellationToken cancellationToken = default)
    {
        var approved = await comments.QueryAsync(new CommentQuery { ContentId = contentId, Statuses = [CommentStatus.Approved], Page = 1, PageSize = 1 }, cancellationToken);
        var pending = await comments.QueryAsync(new CommentQuery { ContentId = contentId, Statuses = [CommentStatus.Pending], Page = 1, PageSize = 1 }, cancellationToken);
        return (approved.Total, pending.Total);
    }

    /// <summary>当前视图：<c>status</c> 是已知状态就是它，否则「全部」。</summary>
    /// <param name="query">地址状态。</param>
    /// <returns>状态；「全部」为 <see langword="null"/>。</returns>
    public static string? View(ListQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return CommentStatus.IsKnown(query.Status) ? query.Status : null;
    }

    /// <summary>批量操作（照 WordPress get_bulk_actions：全部 / 已批准有驳回，全部 / 待审有批准，回收站有恢复、垃圾有不是垃圾评论，回收站 / 垃圾是永久删除、其余移动至回收站）。</summary>
    private static List<CommentRowAction> BulkActions(string? view, IStringLocalizer translator)
    {
        var actions = new List<CommentRowAction>();
        if (view is null or CommentStatus.Approved)
        {
            actions.Add(new CommentRowAction(Actions.Pending, translator["Dashboard.Unapprove"].Value));
        }

        if (view is null or CommentStatus.Pending)
        {
            actions.Add(new CommentRowAction(Actions.Approve, translator["Dashboard.Approve"].Value));
        }

        if (view is not CommentStatus.Spam)
        {
            actions.Add(new CommentRowAction(Actions.Spam, translator["CommentEdit.MarkAsSpam"].Value));
        }

        if (view == CommentStatus.Trashed)
        {
            actions.Add(new CommentRowAction(Actions.Untrash, translator["DiagnosticsPage.Restore"].Value));
        }
        else if (view == CommentStatus.Spam)
        {
            actions.Add(new CommentRowAction(Actions.Unspam, translator["CommentList.NotSpam"].Value));
        }

        actions.Add(view is CommentStatus.Trashed or CommentStatus.Spam
            ? new CommentRowAction(Actions.Delete, translator["Mediapicker.DeletePermanently"].Value, "is-danger", translator["CommentList.TheRepliesAreDeletedAlongWithIt"].Value)
            : new CommentRowAction(Actions.Trash, translator["CommentEdit.MoveToTrash"].Value));
        return actions;
    }

    /// <summary>网址显示的文字（同 WordPress column_author）：去掉 http(s):// 与 www.、末尾的斜杠；超过 50 个字符取前 49 个加「…」。</summary>
    private static string UrlLabel(string url)
    {
        var label = UrlPrefix().Replace(url, "").TrimEnd('/');
        return label.Length > 50 ? label[..49] + "…" : label;
    }

    [GeneratedRegex(@"^https?://(www\.)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlPrefix();

    /// <summary>某个视图列出哪些状态：「全部」是待审 + 已批准（同 WordPress，不含垃圾与回收站）。</summary>
    private static IReadOnlyList<string> ViewStatuses(string? view) => view is null ? [CommentStatus.Pending, CommentStatus.Approved] : [view];

    private static long? ContentFilter(ListQuery query) => query.Number("content") is { } id && id > 0 ? id : null;

    private static CommentQuery BaseQuery(ListQuery query) => new()
    {
        ContentId = ContentFilter(query),
        Search = query.Search,
        Order = query.Order == DateOrder ? CommentOrder.OldestFirst : CommentOrder.NewestFirst,
    };

    /// <summary>标签页计数：每个状态各取一条拿总数。</summary>
    private async Task<CommentCounts> TabCountsAsync(CommentQuery baseQuery, CancellationToken cancellationToken)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var status in CommentStatus.All)
        {
            var one = await comments.QueryAsync(baseQuery with { Statuses = [status], Page = 1, PageSize = 1 }, cancellationToken);
            counts[status] = one.Total;
        }

        var pending = counts[CommentStatus.Pending];
        var approved = counts[CommentStatus.Approved];
        return new CommentCounts(pending + approved, pending, approved, counts[CommentStatus.Spam], counts[CommentStatus.Trashed], 0, 0);
    }

    /// <summary>地址里批量操作做完的参数 → 提示（照 WordPress edit-comments.php 的消息与「撤销」）。</summary>
    private static CommentNotice? Notice(ListQuery query, IStringLocalizer translator)
    {
        var lines = new List<(string, string?)>();
        void Add(string key, string format, string? undo = null)
        {
            if (query.Number(key) is { } n && n > 0)
            {
                lines.Add((string.Format(CultureInfo.InvariantCulture, format, n), undo));
            }
        }

        Add("approved", translator["CommentList.ApprovedComments"].Value);
        Add("unapproved", translator["CommentList.UnapprovedComments"].Value);
        Add("spammed", translator["CommentList.MarkedCommentsAsSpam"].Value, Actions.Unspam);
        Add("unspammed", translator["CommentList.RestoredCommentsFromSpam"].Value);
        Add("trashed", translator["CommentList.MovedCommentsToTheTrash"].Value, Actions.Untrash);
        Add("untrashed", translator["CommentList.CommentsRestoredFromTheTrash"].Value);
        Add("deleted", translator["CommentList.PermanentlyDeletedComments"].Value);
        return lines.Count == 0 ? null : new CommentNotice(lines, query.Text("ids"));
    }

    /// <summary>?same=ID 的那一句（照 edit-comments.php）：已批准 / 垃圾的给「编辑评论」，回收站里的给「查看回收站」；待审的不会来这里。</summary>
    private static CommentSameNotice? Same(Comment comment, string path, IStringLocalizer translator) => comment.Status switch
    {
        CommentStatus.Approved => new CommentSameNotice(translator["CommentList.ThisCommentHasAlreadyBeenApproved"].Value, translator["CommentEdit.EditComment"].Value, AdminPaths.CommentEdit(comment.Id)),
        CommentStatus.Trashed => new CommentSameNotice(translator["CommentList.ThisCommentIsAlreadyInTheTrash"].Value, translator["CommentList.ViewTrash"].Value, path + "?status=" + CommentStatus.Trashed),
        CommentStatus.Spam => new CommentSameNotice(translator["CommentList.ThisCommentHasAlreadyBeenMarkedAsSpam"].Value, translator["CommentEdit.EditComment"].Value, AdminPaths.CommentEdit(comment.Id)),
        _ => null,
    };

    /// <summary>行要的旁路数据（登录用户、被回复的那条、所属内容与它的评论数）一次取齐，再逐条组装。</summary>
    private async Task<List<CommentListRow>> RowsAsync(IReadOnlyList<Comment> items, ListQuery query, string? view, CancellationToken cancellationToken)
    {
        var userIds = items.Where(static c => c.UserId is not null).Select(static c => c.UserId!.Value).Distinct().ToList();
        var authors = userIds.Count == 0 ? new Dictionary<long, User>() : await users.ForIdsAsync(userIds, cancellationToken);
        var parents = new Dictionary<long, Comment>();
        foreach (var parentId in items.Where(static c => c.ParentId is not null).Select(static c => c.ParentId!.Value).Distinct())
        {
            if (await comments.GetAsync(parentId, cancellationToken) is { } parent)
            {
                parents[parentId] = parent;
            }
        }

        var posts = new Dictionary<long, (Content? Content, string? Edit, string? View)>();
        var principal = currentUser.Principal;
        foreach (var post in items.Select(static c => c.ContentId).Distinct())
        {
            if (await contents.GetAsync(post, cancellationToken) is { } content)
            {
                var type = types.Find(content.Type);
                var edit = type is { ShowInAdmin: true } && await authorizer.CanAsync(principal, ContentOperation.Edit, content, cancellationToken)
                    ? AdminPaths.ContentEdit(content.Type, content.Id) : null;
                var viewUrl = await CommentContentAccess.CanViewAsync(content, type, principal, authorizer, cancellationToken)
                    ? permalinks.PermalinkFor(content) : null;
                posts[content.Id] = (content, edit, viewUrl);
            }
        }

        // 「回复至」列的评论数气泡：每篇内容的已通过 / 待审条数（每篇各取两次总数）
        var tallies = new Dictionary<long, (int Approved, int Pending)>();
        foreach (var post in posts.Keys)
        {
            tallies[post] = await TallyAsync(post, cancellationToken);
        }

        var replyTo = query.Number("reply");
        var full = query.Number("full");
        var rows = new List<CommentListRow>(items.Count);
        foreach (var comment in items)
        {
            var key = comment.Id.ToString(CultureInfo.InvariantCulture);
            var author = comment.UserId is { } userId && authors.TryGetValue(userId, out var user) ? user : null;
            var (content, contentEditUrl, contentUrl) = posts.GetValueOrDefault(comment.ContentId);
            var clamped = comment.Body.Length > ClampLength && full != comment.Id;
            var tally = tallies.GetValueOrDefault(comment.ContentId);
            var inline = comment.Status is not CommentStatus.Spam and not CommentStatus.Trashed;
            var website = comment.UserId is null ? comment.AuthorUrl : author?.Website;
            var parent = comment.ParentId is { } parentId ? parents.GetValueOrDefault(parentId) : null;
            rows.Add(new CommentListRow
            {
                Comment = comment,
                AuthorName = author?.DisplayName ?? (comment.AuthorName.Length > 0 ? comment.AuthorName : null),
                AuthorUrl = string.IsNullOrEmpty(website) ? null : website,
                AuthorUrlLabel = string.IsNullOrEmpty(website) ? null : UrlLabel(website),
                AuthorEmail = author?.Email ?? (comment.AuthorEmail is { Length: > 0 } guestEmail ? guestEmail : null),
                AuthorIp = comment.AuthorIp,
                AuthorIpUrl = comment.AuthorIp is { Length: > 0 } ip
                    ? query.Path + "?q=" + Uri.EscapeDataString(ip) + (view == CommentStatus.Spam ? "&status=" + CommentStatus.Spam : "")
                    : null,
                ContentApproved = tally.Approved,
                ContentPending = tally.Pending,
                ContentPendingUrl = ListQuery.Parse(query.With("content", comment.ContentId.ToString(CultureInfo.InvariantCulture))).With("status", CommentStatus.Pending),
                CommentUrl = contentUrl is not null && comment.Status == CommentStatus.Approved ? contentUrl + "#comment-" + key : null,
                ReplyToName = parent?.AuthorName,
                ReplyToUrl = parent is not null && contentUrl is not null ? contentUrl + "#comment-" + parent.Id.ToString(CultureInfo.InvariantCulture) : null,
                EditUrl = inline ? AdminPaths.CommentEdit(comment.Id) : null,
                ContentTitle = content is null ? null : string.IsNullOrEmpty(content.Title) ? translator["CommentEdit.NoTitle"].Value : content.Title,
                ContentEditUrl = contentEditUrl,
                ContentUrl = contentUrl,
                ContentFilterUrl = query.With("content", comment.ContentId.ToString(CultureInfo.InvariantCulture)),
                Clamped = clamped,
                FullUrl = clamped ? query.With("full", key, resetPage: false) : null,
                Replying = inline && replyTo == comment.Id,
                ReplyUrl = inline ? query.With("reply", key, resetPage: false) : null,
                CancelUrl = query.With("reply", null, resetPage: false),
                Inline = inline,
                IsGuest = comment.UserId is null,
                Status = Describe(comment.Status, translator),
                Actions = RowActions(comment, key, view, translator),
            });
        }

        return rows;
    }

    /// <summary>
    /// 行操作，照 WordPress handle_row_actions 的次序与分视图规则：
    /// 「全部」里批准 / 驳回两个都给（按行状态显示其一，就地换状态）；「待审」「已批准」里批准 / 驳回会让行离开当前视图；
    /// 不是垃圾的都有「标记为垃圾」；回收站给「恢复」、垃圾给「不是垃圾评论」；回收站与垃圾里是「永久删除」，其余是「移至回收站」。
    /// 「回复」「快速编辑」在第一组之后由页面单独画（垃圾、回收站里没有）。
    /// </summary>
    private static List<CommentRowAction> RowActions(Comment comment, string key, string? view, IStringLocalizer translator)
    {
        var status = comment.Status;
        var actions = new List<CommentRowAction>();
        if (view is null)
        {
            actions.Add(new CommentRowAction(Actions.Approve + ":" + key, translator["Dashboard.Approve"].Value, "is-success") { Key = "approve", Kind = "dim", Flash = "dim", AriaLabel = translator["Dashboard.ApproveThisComment"].Value });
            actions.Add(new CommentRowAction(Actions.Pending + ":" + key, translator["Dashboard.Unapprove"].Value, "is-warning") { Key = "unapprove", Kind = "dim", Flash = "dim", AriaLabel = translator["Dashboard.UnapproveThisComment"].Value });
        }
        else if (status == CommentStatus.Approved)
        {
            actions.Add(new CommentRowAction(Actions.Pending + ":" + key, translator["Dashboard.Unapprove"].Value, "is-warning") { Key = "unapprove", Flash = "dim", AriaLabel = translator["Dashboard.UnapproveThisComment"].Value });
        }
        else if (status == CommentStatus.Pending)
        {
            actions.Add(new CommentRowAction(Actions.Approve + ":" + key, translator["Dashboard.Approve"].Value, "is-success") { Key = "approve", Flash = "dim", AriaLabel = translator["Dashboard.ApproveThisComment"].Value });
        }

        if (status != CommentStatus.Spam)
        {
            actions.Add(new CommentRowAction(Actions.Spam + ":" + key, translator["Dashboard.MarkAsSpam"].Value, "is-danger") { Key = "spam", Undo = "spam", AriaLabel = translator["Dashboard.MarkThisCommentAsSpam"].Value });
        }
        else
        {
            actions.Add(new CommentRowAction(Actions.Unspam + ":" + key, translator["CommentList.NotSpam"].Value, "is-success") { Key = "unspam", Flash = "restore", AriaLabel = translator["CommentList.RestoreThisCommentFromTheSpam"].Value });
        }

        if (status == CommentStatus.Trashed)
        {
            actions.Add(new CommentRowAction(Actions.Untrash + ":" + key, translator["DiagnosticsPage.Restore"].Value, "is-success") { Key = "untrash", Flash = "restore", AriaLabel = translator["CommentList.RestoreThisCommentFromTheTrash"].Value });
        }

        actions.Add(status is CommentStatus.Spam or CommentStatus.Trashed
            ? new CommentRowAction(Actions.Delete + ":" + key, translator["Mediapicker.DeletePermanently"].Value, "is-danger", translator["CommentList.TheRepliesAreDeletedAlongWithIt"].Value) { Key = "delete", AriaLabel = translator["CommentList.DeleteThisCommentPermanently"].Value }
            : new CommentRowAction(Actions.Trash + ":" + key, translator["PostSummary.MoveToTrash"].Value, "is-danger") { Key = "trash", Undo = "trash", AriaLabel = translator["Dashboard.MoveThisCommentToTheTrash"].Value });
        return actions;
    }
}
