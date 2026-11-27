using System.Globalization;
using Microsoft.Extensions.Localization;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>「概览」里的一项：某个内容类型已发布的条数。</summary>
/// <param name="Type">类型名。</param>
/// <param name="Text">整句（「4 篇已发布的文章」）。</param>
/// <param name="Icon">图标名。</param>
/// <param name="Url">列表页（已发布视图）。</param>
public sealed record DashboardGlance(string Type, string Text, string Icon, string Url);

/// <summary>「动态」里的一条内容（最近发布 / 即将发布）。</summary>
/// <param name="When">时间文字（「今天 5:57 上午」）。</param>
/// <param name="At">时间。</param>
/// <param name="Title">标题。</param>
/// <param name="EditUrl">编辑地址；不能编辑为 <see langword="null"/>。</param>
public sealed record DashboardActivityItem(string When, DateTimeOffset At, string Title, string? EditUrl);

/// <summary>「动态」里的一条近期评论。</summary>
/// <param name="Comment">评论。</param>
/// <param name="ContentTitle">所属内容的标题。</param>
/// <param name="ContentUrl">所属内容的编辑地址；找不到为 <see langword="null"/>。</param>
/// <param name="Excerpt">正文摘录（纯文本）。</param>
public sealed record DashboardComment(Comment Comment, string ContentTitle, string? ContentUrl, string Excerpt);

/// <summary>近期评论下面的视图链接（同 WordPress「全部（1）| 待审（0）…」）。</summary>
/// <param name="Label">名字。</param>
/// <param name="Count">条数。</param>
/// <param name="Url">评论列表地址。</param>
public sealed record DashboardCommentView(string Label, int Count, string Url);

/// <summary>「快速草稿」下面「您最近的草稿」的一条。</summary>
/// <param name="Title">标题。</param>
/// <param name="EditUrl">编辑地址。</param>
/// <param name="Date">日期文字（「2026年10月25日」）。</param>
/// <param name="At">更新时间。</param>
/// <param name="Excerpt">正文开头；没有正文为 <see langword="null"/>。</param>
public sealed record DashboardDraft(string Title, string EditUrl, string Date, DateTimeOffset At, string? Excerpt);

/// <summary>仪表盘数据（照 WordPress index.php 的四个小工具）。</summary>
public sealed record DashboardModel
{
    /// <summary>空模型。</summary>
    public static DashboardModel Empty { get; } = new();

    /// <summary>站点健康；没有 <c>site:diagnostics</c> 为 <see langword="null"/>（不显示这个小工具）。</summary>
    public SiteHealthReport? Health { get; init; }

    /// <summary>概览：各内容类型已发布的条数。</summary>
    public IReadOnlyList<DashboardGlance> Glance { get; init; } = [];

    /// <summary>已批准的评论数；评论模块没启用或不能审核为 <see langword="null"/>。</summary>
    public int? ApprovedComments { get; init; }

    /// <summary>待审评论数。</summary>
    public int PendingComments { get; init; }

    /// <summary>当前主题名；没有主题为 <see langword="null"/>。</summary>
    public string? ThemeName { get; init; }

    /// <summary>能否进主题页（主题名做成链接）。</summary>
    public bool CanManageThemes { get; init; }

    /// <summary>最近发布。</summary>
    public IReadOnlyList<DashboardActivityItem> Published { get; init; } = [];

    /// <summary>即将发布（定时）。</summary>
    public IReadOnlyList<DashboardActivityItem> Scheduled { get; init; } = [];

    /// <summary>近期评论；不能审核为空。</summary>
    public IReadOnlyList<DashboardComment> Comments { get; init; } = [];

    /// <summary>近期评论下面的视图链接；不能审核为空。</summary>
    public IReadOnlyList<DashboardCommentView> CommentViews { get; init; } = [];

    /// <summary>能否审核评论（评论模块启用且有能力）。</summary>
    public bool CanModerate { get; init; }

    /// <summary>快速草稿建的内容类型；不能新建任何类型为 <see langword="null"/>（不显示这个小工具）。</summary>
    public ContentTypeDefinition? DraftType { get; init; }

    /// <summary>当前用户最近的草稿。</summary>
    public IReadOnlyList<DashboardDraft> Drafts { get; init; } = [];

    /// <summary>「动态」有没有可显示的东西。</summary>
    public bool HasActivity => Published.Count > 0 || Scheduled.Count > 0 || Comments.Count > 0;
}

/// <summary>按当前用户的能力拼仪表盘（照 WordPress index.php）：站点健康状态、概览、动态、快速草稿。请求作用域。</summary>
public sealed class DashboardService(
    AdminContext admin,
    AdminClock clock,
    IContentTypeRegistry types,
    IContentStore contents,
    IThemeCatalog themes,
    SiteHealthService health,
    IServiceProvider services,
    IStringLocalizer translator)
{
    private const string CommentsModuleId = "netpress.comments";

    /// <summary>「最近发布」「即将发布」各列几条（同 WordPress）。</summary>
    public const int ActivityCount = 5;

    /// <summary>「近期评论」列几条（同 WordPress）。</summary>
    public const int CommentCount = 5;

    /// <summary>「您最近的草稿」列几条（同 WordPress）。</summary>
    public const int DraftCount = 3;

    /// <summary>取数据。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>仪表盘。</returns>
    public async Task<DashboardModel> LoadAsync(CancellationToken cancellationToken = default)
    {
        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        var editable = new List<(ContentTypeDefinition Type, bool Others)>();
        ContentTypeDefinition? draftType = null;
        foreach (var type in types.All)
        {
            if (!type.ShowInAdmin)
            {
                continue;
            }

            var group = type.EffectiveCapabilityType;
            var others = owned.Contains(Capabilities.Content(group, Capabilities.EditOthers));
            if (others || owned.Contains(Capabilities.Content(group, Capabilities.Edit)))
            {
                editable.Add((type, others));
            }

            if (draftType is null && owned.Contains(Capabilities.Content(group, Capabilities.Create)))
            {
                draftType = type;
            }
        }

        var glance = new List<DashboardGlance>();
        foreach (var (type, _) in editable)
        {
            var page = await contents.QueryAsync(ContentQuery.For(type.Name).WithStatus(ContentStatus.Published).Paged(1, 1) with { NoCache = true }, cancellationToken);
            var label = type.Name == "post"
                ? translator["Dashboard.PublishedPostsCount", page.Total, admin.Localize(type.PluginId, type.Label)].Value
                : translator["Dashboard.PublishedItemsCount", page.Total, admin.Localize(type.PluginId, type.Label)].Value;
            glance.Add(new DashboardGlance(type.Name, label, type.Icon, AdminPaths.ContentList(type.Name) + "?status=" + ContentStatus.Published));
        }

        var names = editable.Select(static e => e.Type.Name).ToList();
        var published = names.Count == 0 ? [] : await ActivityAsync(ContentQuery.For(names).WithStatus(ContentStatus.Published).OrderBy(ContentOrder.PublishedDescending), editable, cancellationToken);
        var scheduled = names.Count == 0 ? [] : await ScheduledActivityAsync(editable, cancellationToken);

        var commentsEnabled = admin.Descriptor.Plugins.Any(static p => p.Id == CommentsModuleId);
        var canModerate = commentsEnabled && owned.Contains(Capabilities.CommentsModerate) && services.GetService(typeof(ICommentStore)) is ICommentStore;
        int? approved = null;
        var pending = 0;
        IReadOnlyList<DashboardComment> recentComments = [];
        IReadOnlyList<DashboardCommentView> views = [];
        if (canModerate && services.GetService(typeof(ICommentStore)) is ICommentStore commentStore)
        {
            async Task<int> CountAsync(string status) => (await commentStore.QueryAsync(new CommentQuery { Statuses = [status], PageSize = 1 }, cancellationToken)).Total;
            pending = await CountAsync(CommentStatus.Pending);
            var approvedCount = await CountAsync(CommentStatus.Approved);
            approved = approvedCount;
            var spam = await CountAsync(CommentStatus.Spam);
            var trashed = await CountAsync(CommentStatus.Trashed);
            views =
            [
                new(translator["PatternsPanel.All"].Value, pending + approvedCount + spam, "/admin/comments"),
                new(translator["Format.PendingReview"].Value, pending, "/admin/comments?status=" + CommentStatus.Pending),
                new(translator["CommentEdit.Approved"].Value, approvedCount, "/admin/comments?status=" + CommentStatus.Approved),
                new(translator["CommentEdit.Spam"].Value, spam, "/admin/comments?status=" + CommentStatus.Spam),
                new(translator["Format.Trash"].Value, trashed, "/admin/comments?status=" + CommentStatus.Trashed),
            ];
            recentComments = await RecentCommentsAsync(commentStore, cancellationToken);
        }

        IReadOnlyList<DashboardDraft> drafts = draftType is null ? [] : await DraftsAsync(draftType.Name, cancellationToken);
        var theme = admin.Descriptor.Theme is { } themeId ? themes.Find(themeId) : null;
        return new DashboardModel
        {
            Health = owned.Contains(Capabilities.SiteDiagnostics) ? await health.EvaluateAsync(cancellationToken) : null,
            Glance = glance,
            ApprovedComments = approved,
            PendingComments = pending,
            ThemeName = theme?.Name,
            CanManageThemes = owned.Contains(Capabilities.SiteThemes),
            Published = published,
            Scheduled = scheduled,
            Comments = recentComments,
            CommentViews = views,
            CanModerate = canModerate,
            DraftType = draftType,
            Drafts = drafts,
        };
    }

    /// <summary>当前用户最近改过的几篇草稿（「快速草稿」下面「您最近的草稿」，新的在前）。</summary>
    /// <param name="type">内容类型名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>草稿；没登录为空。</returns>
    public async Task<IReadOnlyList<DashboardDraft>> DraftsAsync(string type, CancellationToken cancellationToken = default)
    {
        if (admin.UserId is not { } userId)
        {
            return [];
        }

        var page = await contents.QueryAsync(ContentQuery.For(type).WithStatus(ContentStatus.Draft).OrderBy(ContentOrder.UpdatedDescending).Paged(1, DraftCount) with { AuthorId = userId, NoCache = true }, cancellationToken);
        return [.. page.Items.Select(c => new DashboardDraft(
            string.IsNullOrEmpty(c.Title) ? translator["PublishPanel.NoTitle"].Value : c.Title,
            AdminPaths.ContentEdit(c.Type, c.Id),
            DateText(c.UpdatedAt),
            c.UpdatedAt,
            Excerpt(c.Body, 40)))];
    }

    /// <summary>「动态」里的时间写法（WordPress 中文）：今天 / 明天 / 昨天 + 时刻，今年「10月25日」，更早带年份；时刻是「5:57 上午」。</summary>
    /// <param name="value">时间。</param>
    /// <returns>文字。</returns>
    public string ActivityText(DateTimeOffset value)
    {
        var local = clock.Local(value);
        var now = clock.Now;
        var days = (local.Date - now.Date).Days;
        var day = days switch
        {
            0 => translator["Datepicker.Today"].Value,
            1 => translator["Dashboard.Tomorrow"].Value,
            -1 => translator["Dashboard.Yesterday"].Value,
            _ when local.Year == now.Year => local.ToString(translator["Dashboard.MMMD"].Value, CultureInfo.InvariantCulture),
            _ => local.ToString(translator["Dashboard.MMMDYyyy"].Value, CultureInfo.InvariantCulture),
        };
        var hour = local.Hour % 12 == 0 ? 12 : local.Hour % 12;
        return $"{day} {hour.ToString(CultureInfo.InvariantCulture)}{local.ToString(":mm", CultureInfo.InvariantCulture)} {(local.Hour < 12 ? translator["DateTimePicker.Am"].Value : translator["DateTimePicker.Pm"].Value)}";
    }

    private string DateText(DateTimeOffset value) => clock.Local(value).ToString(translator["Dashboard.MMMDYyyy"].Value, CultureInfo.InvariantCulture);

    private async Task<IReadOnlyList<DashboardActivityItem>> ActivityAsync(ContentQuery query, List<(ContentTypeDefinition Type, bool Others)> editable, CancellationToken cancellationToken)
    {
        var page = await contents.QueryAsync(query.Paged(1, ActivityCount) with { NoCache = true }, cancellationToken);
        return ToActivityItems(page.Items, editable);
    }

    private async Task<IReadOnlyList<DashboardActivityItem>> ScheduledActivityAsync(List<(ContentTypeDefinition Type, bool Others)> editable, CancellationToken cancellationToken)
    {
        var othersTypes = editable.Where(static e => e.Others).Select(static e => e.Type.Name).ToList();
        var ownTypes = editable.Where(static e => !e.Others).Select(static e => e.Type.Name).ToList();

        if (ownTypes.Count == 0)
        {
            return othersTypes.Count == 0 ? [] : await ActivityAsync(ContentQuery.For(othersTypes).WithStatus(ContentStatus.Scheduled).OrderBy(ContentOrder.PublishedAscending), editable, cancellationToken);
        }

        if (othersTypes.Count == 0)
        {
            return admin.UserId is not { } onlyOwnUserId
                ? []
                : await ActivityAsync(ContentQuery.For(ownTypes).WithStatus(ContentStatus.Scheduled).OrderBy(ContentOrder.PublishedAscending) with { AuthorId = onlyOwnUserId }, editable, cancellationToken);
        }

        var combined = new List<Content>(ActivityCount * 2);
        var othersPage = await contents.QueryAsync(ContentQuery.For(othersTypes).WithStatus(ContentStatus.Scheduled).OrderBy(ContentOrder.PublishedAscending).Paged(1, ActivityCount) with { NoCache = true }, cancellationToken);
        combined.AddRange(othersPage.Items);
        if (admin.UserId is { } userId)
        {
            var ownPage = await contents.QueryAsync(ContentQuery.For(ownTypes).WithStatus(ContentStatus.Scheduled).OrderBy(ContentOrder.PublishedAscending).Paged(1, ActivityCount) with { AuthorId = userId, NoCache = true }, cancellationToken);
            combined.AddRange(ownPage.Items);
        }

        combined.Sort(static (left, right) =>
        {
            var cmp = (left.PublishedAt ?? left.UpdatedAt).CompareTo(right.PublishedAt ?? right.UpdatedAt);
            return cmp != 0 ? cmp : left.Id.CompareTo(right.Id);
        });
        if (combined.Count > ActivityCount)
        {
            combined.RemoveRange(ActivityCount, combined.Count - ActivityCount);
        }

        return ToActivityItems(combined, editable);
    }

    private IReadOnlyList<DashboardActivityItem> ToActivityItems(IReadOnlyList<Content> items, List<(ContentTypeDefinition Type, bool Others)> editable) =>
        [.. items.Select(c =>
        {
            var at = c.PublishedAt ?? c.UpdatedAt;
            var canEdit = editable.Any(e => e.Type.Name == c.Type && (e.Others || c.AuthorId == admin.UserId));
            return new DashboardActivityItem(ActivityText(at), at, string.IsNullOrEmpty(c.Title) ? translator["PublishPanel.NoTitle"].Value : c.Title, canEdit ? AdminPaths.ContentEdit(c.Type, c.Id) : null);
        })];

    private async Task<IReadOnlyList<DashboardComment>> RecentCommentsAsync(ICommentStore store, CancellationToken cancellationToken)
    {
        var page = await store.QueryAsync(new CommentQuery { Statuses = [CommentStatus.Pending, CommentStatus.Approved], Order = CommentOrder.NewestFirst, PageSize = CommentCount }, cancellationToken);
        var result = new List<DashboardComment>(page.Items.Count);
        foreach (var comment in page.Items)
        {
            var content = await contents.GetAsync(comment.ContentId, cancellationToken);
            result.Add(new DashboardComment(
                comment,
                content is null ? "#" + comment.ContentId.ToString(CultureInfo.InvariantCulture) : string.IsNullOrEmpty(content.Title) ? translator["PublishPanel.NoTitle"].Value : content.Title,
                content is null ? null : AdminPaths.ContentEdit(content.Type, content.Id),
                Clip(StripTags(comment.Body), 20)));
        }

        return result;
    }

    /// <summary>正文开头的纯文本（段落区块的文字），截到 <paramref name="length"/> 个字。</summary>
    private static string? Excerpt(NetPress.Blocks.BlockTree body, int length)
    {
        var text = string.Join(" ", body.Blocks.Select(static b => b.GetString("text")).Where(static t => !string.IsNullOrWhiteSpace(t)).Select(static t => StripTags(t!)));
        return text.Length == 0 ? null : Clip(text, length);
    }

    private static string Clip(string text, int length) => text.Length <= length ? text : text[..length] + "…";

    private static string StripTags(string html)
    {
        var builder = new System.Text.StringBuilder(html.Length);
        var inTag = false;
        foreach (var c in html)
        {
            if (c == '<')
            {
                inTag = true;
            }
            else if (c == '>')
            {
                inTag = false;
            }
            else if (!inTag)
            {
                builder.Append(c);
            }
        }

        return System.Net.WebUtility.HtmlDecode(builder.ToString()).Replace('\n', ' ').Trim();
    }
}
