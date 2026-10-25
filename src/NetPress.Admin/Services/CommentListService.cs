using System.Globalization;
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

/// <summary>一条评论的行操作（提交到动作端点的按钮）。</summary>
/// <param name="Action">表单里 <c>action</c> 的值。</param>
/// <param name="Label">按钮文字。</param>
/// <param name="Class">按钮上的状态类（<c>is-success</c> / <c>is-danger</c>）。</param>
/// <param name="Confirm">需要确认时的一句话。</param>
public sealed record CommentRowAction(string Action, string Label, string? Class = null, string? Confirm = null);

/// <summary>评论表格的一行。</summary>
public sealed record CommentListRow
{
    /// <summary>评论。</summary>
    public required Comment Comment { get; init; }

    /// <summary>作者显示名；访客没填名字时为 <see langword="null"/>。</summary>
    public string? AuthorName { get; init; }

    /// <summary>作者资料页地址（登录用户）。</summary>
    public string? AuthorUrl { get; init; }

    /// <summary>作者副行：登录名，或「访客 · 邮箱」。</summary>
    public string? AuthorSub { get; init; }

    /// <summary>作者邮箱（访客填的，或登录用户的账户邮箱）；没有为 <see langword="null"/>。</summary>
    public string? AuthorEmail { get; init; }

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

    /// <summary>是否展开了回复框。</summary>
    public bool Replying { get; init; }

    /// <summary>回复框的「回复」入口地址；已展开为 <see langword="null"/>。</summary>
    public string? ReplyUrl { get; init; }

    /// <summary>收起回复框后的地址。</summary>
    public required string CancelUrl { get; init; }

    /// <summary>状态标签：文字与色调。</summary>
    public (string Label, NpTone Tone, string? Icon) Status { get; init; }

    /// <summary>行操作。</summary>
    public IReadOnlyList<CommentRowAction> Actions { get; init; } = [];
}

/// <summary>评论审核页（35 P08）的数据。</summary>
public sealed record CommentListModel
{
    /// <summary>当前地址状态。</summary>
    public required ListQuery Query { get; init; }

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

    /// <summary>是否有筛选在生效。</summary>
    public bool IsFiltered => ContentFilterLabel is not null || Query.Search is not null;
}

/// <summary>
/// 组装评论审核页：状态标签页计数（每个状态各取一次总数）、按内容与关键词筛选、作者（登录用户 / 访客）、所属内容标题与前台地址、
/// 按当前状态给出可去的行操作与批量操作。请求作用域。
/// </summary>
public sealed class CommentListService(ICommentStore comments, IContentStore contents, IContentTypeRegistry types, IUserDirectory users, IPermalinkRouter permalinks)
{
    /// <summary>正文超过这么多字符就折叠成两行。</summary>
    private const int ClampLength = 140;

    /// <summary>查询串里「按提交时间正序」的值。</summary>
    public const string DateOrder = "date";

    /// <summary>动作端点认的动作 ID。</summary>
    public static class Actions
    {
        /// <summary>通过。</summary>
        public const string Approve = "approve";

        /// <summary>打回待审。</summary>
        public const string Pending = "pending";

        /// <summary>标为垃圾。</summary>
        public const string Spam = "spam";

        /// <summary>移到回收站。</summary>
        public const string Trash = "trash";

        /// <summary>彻底删除。</summary>
        public const string Delete = "delete";

        /// <summary>回复（带 <c>body</c>）。</summary>
        public const string Reply = "reply";
    }

    /// <summary>彻底删除前的确认话术（回复会一起删）。</summary>
    public const string DeleteConfirm = "回复会一起删除。";

    /// <summary>某个状态对应的标签文字与色调。</summary>
    /// <param name="status">状态。</param>
    /// <returns>文字、色调与图标。</returns>
    public static (string Label, NpTone Tone, string? Icon) Describe(string status) => status switch
    {
        CommentStatus.Approved => ("已批准", NpTone.Success, null),
        CommentStatus.Pending => ("待审", NpTone.Warning, null),
        CommentStatus.Spam => ("垃圾", NpTone.Danger, null),
        CommentStatus.Trashed => ("回收站", NpTone.Neutral, "trash"),
        _ => (status, NpTone.Neutral, null),
    };

    /// <summary>组装。</summary>
    /// <param name="query">地址状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public async Task<CommentListModel> LoadAsync(ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var contentId = query.Number("content") is { } id && id > 0 ? id : (long?)null;
        // 「提交于」可排序（同 WordPress）：缺省最新的在前，order=date 最早的在前
        var oldestFirst = query.Order == DateOrder;
        var baseQuery = new CommentQuery { ContentId = contentId, Search = query.Search, Order = oldestFirst ? CommentOrder.OldestFirst : CommentOrder.NewestFirst };

        // 标签页计数：每个状态各取一条拿总数；「全部」是待审 + 已通过 + 垃圾（不含回收站）
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var status in CommentStatus.All)
        {
            var one = await comments.QueryAsync(baseQuery with { Statuses = [status], Page = 1, PageSize = 1 }, cancellationToken);
            counts[status] = one.Total;
        }

        var visible = new[] { CommentStatus.Pending, CommentStatus.Approved, CommentStatus.Spam };
        var all = visible.Sum(s => counts[s]);
        var current = CommentStatus.IsKnown(query.Status) ? query.Status : null;
        var tabs = new List<CommentStatusTab>
        {
            new(null, "全部", all, query.With("status", null), current is null, false),
            new(CommentStatus.Pending, "待审", counts[CommentStatus.Pending], query.With("status", CommentStatus.Pending), current == CommentStatus.Pending, counts[CommentStatus.Pending] > 0),
            new(CommentStatus.Approved, "已批准", counts[CommentStatus.Approved], query.With("status", CommentStatus.Approved), current == CommentStatus.Approved, false),
            new(CommentStatus.Spam, "垃圾", counts[CommentStatus.Spam], query.With("status", CommentStatus.Spam), current == CommentStatus.Spam, false),
            new(CommentStatus.Trashed, "回收站", counts[CommentStatus.Trashed], query.With("status", CommentStatus.Trashed), current == CommentStatus.Trashed, false),
        };
        var inTrash = current == CommentStatus.Trashed;

        var page = await comments.QueryAsync(baseQuery with
        {
            Statuses = current is null ? [.. visible] : [current],
            Page = query.Page,
            PageSize = query.PageSize,
        }, cancellationToken);

        // 行要的旁路数据：登录用户、被回复的那条、所属内容
        var userIds = page.Items.Where(static c => c.UserId is not null).Select(static c => c.UserId!.Value).Distinct().ToList();
        var authors = userIds.Count == 0 ? new Dictionary<long, User>() : await users.ForIdsAsync(userIds, cancellationToken);
        var parents = new Dictionary<long, Comment>();
        foreach (var parentId in page.Items.Where(static c => c.ParentId is not null).Select(static c => c.ParentId!.Value).Distinct())
        {
            if (await comments.GetAsync(parentId, cancellationToken) is { } parent)
            {
                parents[parentId] = parent;
            }
        }

        var posts = new Dictionary<long, Content>();
        foreach (var post in page.Items.Select(static c => c.ContentId).Distinct())
        {
            if (await contents.GetAsync(post, cancellationToken) is { } content)
            {
                posts[content.Id] = content;
            }
        }

        // 「回复至」列的评论数气泡：每篇内容的已通过 / 待审条数（每篇各取两次总数）
        var tallies = new Dictionary<long, (int Approved, int Pending)>();
        foreach (var post in posts.Keys)
        {
            var approvedCount = await comments.QueryAsync(new CommentQuery { ContentId = post, Statuses = [CommentStatus.Approved], Page = 1, PageSize = 1 }, cancellationToken);
            var pendingCount = await comments.QueryAsync(new CommentQuery { ContentId = post, Statuses = [CommentStatus.Pending], Page = 1, PageSize = 1 }, cancellationToken);
            tallies[post] = (approvedCount.Total, pendingCount.Total);
        }

        var replyTo = query.Number("reply");
        var full = query.Number("full");
        var rows = new List<CommentListRow>(page.Items.Count);
        foreach (var comment in page.Items)
        {
            var key = comment.Id.ToString(CultureInfo.InvariantCulture);
            var author = comment.UserId is { } userId && authors.TryGetValue(userId, out var user) ? user : null;
            var content = posts.GetValueOrDefault(comment.ContentId);
            var type = content is null ? null : types.Find(content.Type);
            var clamped = comment.Body.Length > ClampLength && full != comment.Id;
            var tally = tallies.GetValueOrDefault(comment.ContentId);
            var contentUrl = content is null || !content.IsPublished || type?.IsPublic != true ? null : permalinks.PermalinkFor(content);
            rows.Add(new CommentListRow
            {
                Comment = comment,
                AuthorName = author?.DisplayName ?? (comment.AuthorName.Length > 0 ? comment.AuthorName : null),
                AuthorUrl = author is null ? null : "/admin/users/" + author.Id.ToString(CultureInfo.InvariantCulture),
                AuthorSub = author?.UserName ?? (comment.AuthorEmail is { Length: > 0 } email ? "访客 · " + email : "访客"),
                AuthorEmail = author?.Email ?? (comment.AuthorEmail is { Length: > 0 } guestEmail ? guestEmail : null),
                ContentApproved = tally.Approved,
                ContentPending = tally.Pending,
                ContentPendingUrl = ListQuery.Parse(query.With("content", comment.ContentId.ToString(CultureInfo.InvariantCulture))).With("status", CommentStatus.Pending),
                CommentUrl = contentUrl is not null && comment.Status == CommentStatus.Approved ? contentUrl + "#comment-" + key : null,
                ReplyToName = comment.ParentId is { } parentId && parents.TryGetValue(parentId, out var parent) ? parent.AuthorName : null,
                ContentTitle = content is null ? null : string.IsNullOrEmpty(content.Title) ? "(无标题)" : content.Title,
                ContentEditUrl = content is null || type is null || !type.ShowInAdmin ? null : AdminPaths.ContentEdit(content.Type, content.Id),
                ContentUrl = contentUrl,
                ContentFilterUrl = query.With("content", comment.ContentId.ToString(CultureInfo.InvariantCulture)),
                Clamped = clamped,
                FullUrl = clamped ? query.With("full", key, resetPage: false) : null,
                Replying = replyTo == comment.Id,
                ReplyUrl = replyTo == comment.Id ? null : query.With("reply", key, resetPage: false),
                CancelUrl = query.With("reply", null, resetPage: false),
                Status = Describe(comment.Status),
                Actions = RowActions(comment, key),
            });
        }

        string? contentLabel = null;
        if (contentId is { } filtered)
        {
            var content = posts.GetValueOrDefault(filtered) ?? await contents.GetAsync(filtered, cancellationToken);
            contentLabel = content is null
                ? filtered.ToString(CultureInfo.InvariantCulture)
                : string.IsNullOrEmpty(content.Title) ? "(无标题)" : content.Title;
        }

        return new CommentListModel
        {
            Query = query,
            Tabs = tabs,
            Rows = rows,
            Page = page,
            BulkActions = inTrash
                ? [new CommentRowAction(Actions.Pending, "驳回"), new CommentRowAction(Actions.Approve, "批准"), new CommentRowAction(Actions.Delete, "永久删除", "is-danger", DeleteConfirm)]
                : [new CommentRowAction(Actions.Pending, "驳回"), new CommentRowAction(Actions.Approve, "批准"), new CommentRowAction(Actions.Spam, "标记为垃圾评论"), new CommentRowAction(Actions.Trash, "移动至回收站")],
            InTrash = inTrash,
            ContentFilterLabel = contentLabel,
            ContentFilterRemoveUrl = contentId is null ? null : query.With("content", null),
            ClearUrl = query.Without(["content", "q", "full", "reply"]),
            DateSorted = oldestFirst ? "asc" : "desc",
            DateSortUrl = query.With("order", oldestFirst ? null : DateOrder),
        };
    }

    /// <summary>按当前状态给出可去的状态（不含「回复」，它是链接）；文字与颜色照 WordPress 的行操作：批准绿、驳回黄、垃圾与回收站红。</summary>
    private static List<CommentRowAction> RowActions(Comment comment, string key) => comment.Status switch
    {
        CommentStatus.Pending =>
        [
            new CommentRowAction(Actions.Approve + ":" + key, "批准", "is-success"),
            new CommentRowAction(Actions.Spam + ":" + key, "标记为垃圾", "is-danger"),
            new CommentRowAction(Actions.Trash + ":" + key, "移至回收站", "is-danger"),
        ],
        CommentStatus.Approved =>
        [
            new CommentRowAction(Actions.Pending + ":" + key, "驳回", "is-warning"),
            new CommentRowAction(Actions.Spam + ":" + key, "标记为垃圾", "is-danger"),
            new CommentRowAction(Actions.Trash + ":" + key, "移至回收站", "is-danger"),
        ],
        CommentStatus.Spam =>
        [
            new CommentRowAction(Actions.Approve + ":" + key, "不是垃圾评论", "is-success"),
            new CommentRowAction(Actions.Pending + ":" + key, "驳回", "is-warning"),
            new CommentRowAction(Actions.Trash + ":" + key, "移至回收站", "is-danger"),
        ],
        _ =>
        [
            new CommentRowAction(Actions.Approve + ":" + key, "还原", "is-success"),
            new CommentRowAction(Actions.Pending + ":" + key, "驳回", "is-warning"),
            new CommentRowAction(Actions.Delete + ":" + key, "永久删除", "is-danger", DeleteConfirm),
        ],
    };
}
