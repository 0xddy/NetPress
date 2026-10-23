using NetPress.Comments;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>仪表盘的一张「待处理」卡。</summary>
/// <param name="Key">键（comments / pending / scheduled / jobs）。</param>
/// <param name="Label">标签。</param>
/// <param name="Icon">图标名。</param>
/// <param name="Count">数字。</param>
/// <param name="Url">点进去的页面。</param>
/// <param name="Danger">数字是否用危险色。</param>
public sealed record DashboardCard(string Key, string Label, string Icon, int Count, string Url, bool Danger = false);

/// <summary>最近更新的一行。</summary>
/// <param name="Content">内容。</param>
/// <param name="TypeLabel">类型显示名。</param>
/// <param name="AuthorName">作者显示名。</param>
public sealed record DashboardRecent(Content Content, string TypeLabel, string? AuthorName);

/// <summary>站点状态卡。</summary>
/// <param name="DescriptorVersion">站点描述版本。</param>
/// <param name="IsSafeMode">是否安全模式。</param>
/// <param name="EnabledPlugins">启用的插件数（不含内置模块）。</param>
/// <param name="SuspendedPlugins">被熔断的插件数。</param>
/// <param name="UpdatablePlugins">可更新的插件数。</param>
/// <param name="PendingJobs">待执行任务数。</param>
/// <param name="FailedJobs">失败任务数。</param>
/// <param name="RetiredAlive">未回收的旧 Shell 数。</param>
/// <param name="Database">数据库提供者名。</param>
/// <param name="ThemeName">当前主题名与版本。</param>
public sealed record DashboardStatus(long DescriptorVersion, bool IsSafeMode, int EnabledPlugins, int SuspendedPlugins, int UpdatablePlugins, int PendingJobs, int FailedJobs, int RetiredAlive, string? Database, string? ThemeName);

/// <summary>内容概览的一项。</summary>
/// <param name="Type">类型名。</param>
/// <param name="Label">显示名。</param>
/// <param name="Icon">图标名。</param>
/// <param name="Count">非回收站的内容数。</param>
/// <param name="Url">列表页。</param>
public sealed record DashboardGlance(string Type, string Label, string Icon, int Count, string Url);

/// <summary>仪表盘数据（35 P02）。</summary>
/// <param name="Cards">待处理卡。</param>
/// <param name="Recent">最近更新。</param>
/// <param name="Status">站点状态；没有 <c>site:diagnostics</c> 为 <see langword="null"/>。</param>
/// <param name="Glance">内容概览。</param>
/// <param name="PrimaryType">「新建」主按钮对应的类型（第一个能新建的内容类型）；没有为 <see langword="null"/>。</param>
/// <param name="CanUpload">能否上传媒体。</param>
/// <param name="CanModerate">能否审核评论（评论模块启用且有能力）。</param>
public sealed record DashboardModel(
    IReadOnlyList<DashboardCard> Cards,
    IReadOnlyList<DashboardRecent> Recent,
    DashboardStatus? Status,
    IReadOnlyList<DashboardGlance> Glance,
    ContentTypeDefinition? PrimaryType,
    bool CanUpload,
    bool CanModerate);

/// <summary>按当前用户的能力拼仪表盘：待处理计数、最近更新（只看自己能编辑的）、站点状态、内容概览。请求作用域。</summary>
public sealed class DashboardService(
    AdminContext admin,
    IContentTypeRegistry types,
    IContentStore contents,
    IUserDirectory users,
    IJobQueue jobs,
    ShellHost shells,
    IPluginStateStore states,
    IPluginUpdater updater,
    IThemeCatalog themes,
    IServiceProvider services)
{
    private const string CommentsModuleId = "netpress.comments";
    private const int RecentCount = 8;

    /// <summary>取数据。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>仪表盘。</returns>
    public async Task<DashboardModel> LoadAsync(CancellationToken cancellationToken = default)
    {
        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        var editable = new List<(ContentTypeDefinition Type, bool Others)>();
        ContentTypeDefinition? primary = null;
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

            if (primary is null && owned.Contains(Capabilities.Content(group, Capabilities.Create)))
            {
                primary = type;
            }
        }

        var commentsEnabled = admin.Descriptor.Plugins.Any(static p => p.Id == CommentsModuleId);
        var canModerate = commentsEnabled && owned.Contains(Capabilities.CommentsModerate);
        var cards = new List<DashboardCard>();
        if (canModerate && services.GetService(typeof(ICommentStore)) is ICommentStore commentStore)
        {
            var pending = await commentStore.QueryAsync(new CommentQuery { Statuses = [CommentStatus.Pending], PageSize = 1 }, cancellationToken);
            cards.Add(new DashboardCard("comments", "待审评论", "comments", pending.Total, "/admin/comments?status=pending"));
        }

        var reviewable = editable.Where(static e => e.Others).Select(static e => e.Type.Name).ToList();
        if (reviewable.Count > 0)
        {
            var pending = await contents.QueryAsync(ContentQuery.For(reviewable).WithStatus(ContentStatus.Pending).Paged(1, 1) with { NoCache = true }, cancellationToken);
            cards.Add(new DashboardCard("pending", "待审内容", "pending", pending.Total, AdminPaths.ContentList(reviewable[0]) + "?status=pending"));
            var scheduled = await contents.QueryAsync(ContentQuery.For(reviewable).WithStatus(ContentStatus.Scheduled).Paged(1, 1) with { NoCache = true }, cancellationToken);
            cards.Add(new DashboardCard("scheduled", "定时发布", "clock", scheduled.Total, AdminPaths.ContentList(reviewable[0]) + "?status=scheduled"));
        }

        DashboardStatus? status = null;
        IReadOnlyDictionary<string, int>? jobCounts = null;
        if (owned.Contains(Capabilities.SiteDiagnostics))
        {
            jobCounts = await jobs.CountsAsync(cancellationToken);
            var failed = jobCounts.GetValueOrDefault(JobStatus.Failed);
            cards.Add(new DashboardCard("jobs", "失败的任务", "jobs", failed, "/admin/jobs?status=failed", Danger: failed > 0));
            status = await BuildStatusAsync(jobCounts, cancellationToken);
        }

        var recent = await LoadRecentAsync(editable, owned, cancellationToken);
        var glance = new List<DashboardGlance>();
        foreach (var (type, _) in editable)
        {
            var page = await contents.QueryAsync(ContentQuery.For(type.Name).WithStatus(ContentStatus.Draft, ContentStatus.Pending, ContentStatus.Scheduled, ContentStatus.Published, ContentStatus.Private).Paged(1, 1) with { NoCache = true }, cancellationToken);
            glance.Add(new DashboardGlance(type.Name, type.Label, type.Icon, page.Total, AdminPaths.ContentList(type.Name)));
        }

        return new DashboardModel(cards, recent, status, glance, primary, owned.Contains(Capabilities.MediaUpload), canModerate);
    }

    private async Task<IReadOnlyList<DashboardRecent>> LoadRecentAsync(List<(ContentTypeDefinition Type, bool Others)> editable, IReadOnlySet<string> owned, CancellationToken cancellationToken)
    {
        var merged = new List<(Content Content, ContentTypeDefinition Type)>();
        foreach (var (type, others) in editable)
        {
            var statuses = new List<string> { ContentStatus.Draft, ContentStatus.Pending, ContentStatus.Scheduled, ContentStatus.Published };
            if (owned.Contains(Capabilities.Content(type.EffectiveCapabilityType, Capabilities.ReadPrivate)))
            {
                statuses.Add(ContentStatus.Private);
            }

            var query = ContentQuery.For(type.Name).WithStatus(statuses).OrderBy(ContentOrder.UpdatedDescending).Paged(1, RecentCount) with { NoCache = true };
            if (!others)
            {
                query = query with { AuthorId = admin.UserId ?? -1 };
            }

            var page = await contents.QueryAsync(query, cancellationToken);
            merged.AddRange(page.Items.Select(c => (c, type)));
        }

        var top = merged.OrderByDescending(static m => m.Content.UpdatedAt).Take(RecentCount).ToList();
        var authorIds = top.Where(static m => m.Content.AuthorId is not null).Select(static m => m.Content.AuthorId!.Value).Distinct().ToList();
        var authors = authorIds.Count == 0 ? new Dictionary<long, User>() : await users.ForIdsAsync(authorIds, cancellationToken);
        return [.. top.Select(m => new DashboardRecent(m.Content, m.Type.Label, m.Content.AuthorId is { } id && authors.TryGetValue(id, out var user) ? user.DisplayName : null))];
    }

    private async Task<DashboardStatus> BuildStatusAsync(IReadOnlyDictionary<string, int> jobCounts, CancellationToken cancellationToken)
    {
        var diagnostics = shells.Diagnostics();
        var all = await states.LoadAsync(cancellationToken);
        var suspended = all.Values.Count(static s => s.SuspendedAt is not null);
        var enabled = admin.Descriptor.Plugins.Count(p => !shells.Current.Plugins.Any(sp => sp.Context.Id == p.Id && sp.Context.IsBuiltIn));
        var theme = admin.Descriptor.Theme is { } themeId ? themes.Find(themeId) : null;
        var database = services.GetService(typeof(IDatabaseProvider)) as IDatabaseProvider;
        return new DashboardStatus(
            diagnostics.Version,
            diagnostics.IsSafeMode,
            enabled,
            suspended,
            updater.Available.Count,
            jobCounts.GetValueOrDefault(JobStatus.Pending),
            jobCounts.GetValueOrDefault(JobStatus.Failed),
            diagnostics.RetiredAlive,
            database?.Name,
            theme is null ? null : $"{theme.Name} {theme.Version}");
    }
}
