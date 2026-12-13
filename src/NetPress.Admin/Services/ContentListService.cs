using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Localization;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Themes;
using NetPress.UI;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>状态标签页。</summary>
/// <param name="Key">查询串里的值；「全部」为空。</param>
/// <param name="Label">显示名。</param>
/// <param name="Count">条数。</param>
/// <param name="Url">地址。</param>
/// <param name="IsCurrent">是否当前。</param>
public sealed record ContentStatusTab(string? Key, string Label, int Count, string Url, bool IsCurrent);

/// <summary>分类法筛选：一个下拉。</summary>
/// <param name="Taxonomy">分类法。</param>
/// <param name="Terms">可选术语（分层的带缩进）。</param>
/// <param name="Selected">选中的 slug。</param>
public sealed record ContentTaxonomyFilter(TaxonomyDefinition Taxonomy, IReadOnlyList<(string Slug, string Label)> Terms, string? Selected);

/// <summary>已选的筛选条件（芯片）。</summary>
/// <param name="Key">键（显示）。</param>
/// <param name="Value">值（显示）。</param>
/// <param name="RemoveUrl">去掉这条后的地址。</param>
public sealed record ContentListChip(string Key, string Value, string RemoveUrl);

/// <summary>内容列表的一个筛选下拉控件（分类法、作者或插件筛选组）。</summary>
/// <param name="Key">筛选键（分类法名、<c>author</c> 或分组名；未分组筛选为空）。</param>
/// <param name="Id">表单控件 <c>id</c>。</param>
/// <param name="Name">查询参数名（<c>term.*</c>、<c>author</c> 或 <c>filter</c>）。</param>
/// <param name="Label">浮层内的可见标签。</param>
/// <param name="AccessibleLabel">工具栏内的读屏标签。</param>
/// <param name="EmptyLabel">工具栏空选项文案。</param>
/// <param name="PopoverEmptyLabel">浮层空选项文案。</param>
/// <param name="Options">候选项。</param>
/// <param name="Selected">当前选中的值。</param>
public sealed record ContentListFilterControl(
    string Key,
    string Id,
    string Name,
    string Label,
    string AccessibleLabel,
    string EmptyLabel,
    string PopoverEmptyLabel,
    IReadOnlyList<(string Value, string Label)> Options,
    string? Selected);

/// <summary>表格的一列。</summary>
/// <param name="Id">列 ID。</param>
/// <param name="Label">表头。</param>
/// <param name="Align">对齐。</param>
/// <param name="SortKey">可排序时的排序键；不可排序为 <see langword="null"/>。</param>
/// <param name="SortUrl">点表头后的地址（切换方向）。</param>
/// <param name="Sorted">当前按它排：<c>asc</c> / <c>desc</c>；否则 <see langword="null"/>。</param>
/// <param name="Kind">列的种类（决定单元格怎么画）。</param>
/// <param name="Taxonomy">分类法列对应的分类法。</param>
/// <param name="Column">插件登记的列（字段列或计算列）。</param>
public sealed record ContentListColumn(string Id, string Label, AdminAlign Align, string? SortKey, string? SortUrl, string? Sorted, ContentColumnKind Kind, TaxonomyDefinition? Taxonomy = null, AdminListColumn? Column = null);

/// <summary>列的种类。</summary>
public enum ContentColumnKind
{
    /// <summary>作者。</summary>
    Author,

    /// <summary>分类法（术语名，逗号分隔，点击筛选）。</summary>
    Taxonomy,

    /// <summary>日期（按状态显示发布 / 定时 / 提交 / 修改时间）。</summary>
    Date,

    /// <summary>字段值。</summary>
    Field,

    /// <summary>计算列。</summary>
    Computed,

    /// <summary>已批准评论数。</summary>
    Comments,
}

/// <summary>表格的一行。</summary>
public sealed record ContentListRow
{
    /// <summary>内容。</summary>
    public required Content Content { get; init; }

    /// <summary>作者显示名；没有为 <see langword="null"/>。</summary>
    public string? AuthorName { get; init; }

    /// <summary>作者筛选地址。</summary>
    public string? AuthorUrl { get; init; }

    /// <summary>已批准评论数。</summary>
    public int CommentCount { get; init; }

    /// <summary>能否打开评论审核页。</summary>
    public bool CanModerateComments { get; init; }

    /// <summary>每个分类法挂的术语。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Term>> Terms { get; init; } = new Dictionary<string, IReadOnlyList<Term>>(StringComparer.Ordinal);

    /// <summary>前台地址（已发布且公开）。</summary>
    public string? Url { get; init; }

    /// <summary>标题后面的标注（同 WordPress get_post_states 的顺序）：密码保护、状态（草稿 / 待审 / 定时 / 私密）、置顶。</summary>
    public IReadOnlyList<string> States { get; init; } = [];

    /// <summary>日期列：说明（已发布 / 定于 / 提交于 / 最后修改）与时间。</summary>
    public (string Label, DateTimeOffset Time) Date { get; init; }

    /// <summary>能否编辑。</summary>
    public bool CanEdit { get; init; }

    /// <summary>紧凑视图在可读、无标题且无密码限制的行标题中显示短摘要。</summary>
    public bool ShowTitleExcerpt { get; init; }

    /// <summary>扩展视图在可读的非层级内容标题下显示摘要。</summary>
    public bool ShowExpandedExcerpt { get; init; }

    /// <summary>摘要需要密码时只显示提示。</summary>
    public bool ProtectedExcerpt { get; init; }

    /// <summary>能否删除（进回收站 / 彻底删除）。</summary>
    public bool CanDelete { get; init; }

    internal bool CanPublish { get; init; }

    /// <summary>计算列与字段列的单元格文字（列 ID → 文字）。</summary>
    public IReadOnlyDictionary<string, string?> Cells { get; init; } = new Dictionary<string, string?>(StringComparer.Ordinal);

    /// <summary>草稿 / 待审 / 定时 / 私密的预览地址（行操作「预览」，同 WordPress）；已发布或不公开的类型为 <see langword="null"/>。</summary>
    public string? PreviewUrl { get; init; }

    /// <summary>快速编辑要的这一行的值（WordPress 每行藏的 <c>div#inline_{id}</c>），JSON；不能编辑为 <see langword="null"/>。</summary>
    public string? Inline { get; init; }
}

/// <summary>快速编辑 / 批量编辑面板（WordPress <c>inline_edit()</c>）的选项。</summary>
public sealed record ContentQuickEditOptions
{
    /// <summary>能发布（状态里有「已发布 / 已计划」与「私密」）。</summary>
    public bool CanPublish { get; init; }

    /// <summary>作者下拉；空表示不能改作者（没有 edit_others）。</summary>
    public IReadOnlyList<NpOption> Authors { get; init; } = [];

    /// <summary>父级下拉（分层类型）：值、显示名与层级（缩进）。</summary>
    public IReadOnlyList<(string Value, string Label, int Level)> Parents { get; init; } = [];

    /// <summary>模板下拉里主题声明的那几项（「默认模板」与「— 无更改 —」由页面自己画）。</summary>
    public IReadOnlyList<NpOption> Templates { get; init; } = [];

    /// <summary>挂接的分类法：分层的给整棵树（复选框），不分层的给标签框。</summary>
    public IReadOnlyList<ContentQuickEditTaxonomy> Taxonomies { get; init; } = [];

    /// <summary>有标题。</summary>
    public bool HasTitle { get; init; }

    /// <summary>有别名（公开类型）。</summary>
    public bool HasSlug { get; init; }

    /// <summary>能改作者的类型。</summary>
    public bool HasAuthor { get; init; }

    /// <summary>分层类型（父级）。</summary>
    public bool HasParent { get; init; }

    /// <summary>有排序。</summary>
    public bool HasOrder { get; init; }

    /// <summary>有模板：这个类型有可选模板才出（同 WordPress 的 <c>get_page_templates()</c> 非空）。</summary>
    public bool HasTemplate => Templates.Count > 0;

    /// <summary>有密码（公开类型；快速编辑里和「私密」互斥，同 WordPress）。</summary>
    public bool HasPassword { get; init; }

    /// <summary>有置顶（类型声明了 <see cref="ContentFeature.Sticky"/>，且能发布）。</summary>
    public bool HasSticky { get; init; }

    /// <summary>有「允许评论」（类型声明了 <see cref="ContentFeature.Comments"/>）。</summary>
    public bool HasComments { get; init; }
}

/// <summary>快速编辑里的一个分类法。</summary>
/// <param name="Taxonomy">分类法。</param>
/// <param name="CanAssign">能不能给内容挂它的术语。</param>
/// <param name="Tree">分层分类法的术语树（术语、深度）；不分层的为空。</param>
public sealed record ContentQuickEditTaxonomy(TaxonomyDefinition Taxonomy, bool CanAssign, IReadOnlyList<(Term Term, int Depth)> Tree);

/// <summary>内容列表页（35 P04）的数据。</summary>
public sealed record ContentListModel
{
    /// <summary>当前账号选择了扩展视图。</summary>
    public bool Expanded { get; init; }

    /// <summary>内容类型。</summary>
    public required ContentTypeDefinition Type { get; init; }

    /// <summary>当前地址状态。</summary>
    public required ListQuery Query { get; init; }

    /// <summary>状态标签页。</summary>
    public required IReadOnlyList<ContentStatusTab> Tabs { get; init; }

    /// <summary>分类法筛选。</summary>
    public required IReadOnlyList<ContentTaxonomyFilter> Taxonomies { get; init; }

    /// <summary>可用的开关式筛选。</summary>
    public required IReadOnlyList<AdminListFilter> Filters { get; init; }

    /// <summary>作者下拉的候选（只有能编辑他人内容时才给）。</summary>
    public IReadOnlyList<User> Authors { get; init; } = [];

    /// <summary>已选的筛选（芯片）。</summary>
    public required IReadOnlyList<ContentListChip> Chips { get; init; }

    /// <summary>清除全部筛选后的地址。</summary>
    public required string ClearUrl { get; init; }

    /// <summary>直接平铺在工具栏主行的筛选控件（最多 3 个）。</summary>
    public IReadOnlyList<ContentListFilterControl> PrimaryFilters { get; init; } = [];

    /// <summary>折叠在「更多筛选」浮层中的筛选控件。</summary>
    public IReadOnlyList<ContentListFilterControl> OverflowFilters { get; init; } = [];

    /// <summary>重置全部折叠筛选后的地址（保留主行筛选与搜索词）。</summary>
    public string OverflowResetUrl { get; init; } = "";

    /// <summary>列。</summary>
    public required IReadOnlyList<ContentListColumn> Columns { get; init; }

    /// <summary>缺省隐藏的列 ID（用户未保存过显示选项时默认不勾选，仍在「显示选项」中可按需打开）。</summary>
    public IReadOnlySet<string> DefaultHiddenColumns { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>行。</summary>
    public required IReadOnlyList<ContentListRow> Rows { get; init; }

    /// <summary>结果页（分页信息）。</summary>
    public required ContentPage Page { get; init; }

    /// <summary>能否新建。</summary>
    public bool CanCreate { get; init; }

    /// <summary>是否在回收站标签页。</summary>
    public bool InTrash { get; init; }

    /// <summary>批量操作：核心的（edit / trash / restore / delete / publish）与插件登记的。</summary>
    public required IReadOnlyList<(string Id, string Label, bool Danger)> BulkActions { get; init; }

    /// <summary>快速编辑 / 批量编辑的选项；本页没有能编辑的行或在回收站里为 <see langword="null"/>。</summary>
    public ContentQuickEditOptions? QuickEdit { get; init; }

    /// <summary>回收站里能「清空回收站」（同 WordPress 的 delete_all）。</summary>
    public bool CanEmptyTrash { get; init; }

    /// <summary>是否有任何筛选在生效。</summary>
    public bool IsFiltered => Chips.Count > 0 || Query.Search is not null;
}

/// <summary>组装内容列表页：按能力限定范围（没有 edit_others 只看自己的）、状态计数、分类法与插件筛选、核心列 + 插件列、行级能力。请求作用域。</summary>
public sealed class ContentListService(
    AdminContext admin,
    ITaxonomyRegistry taxonomies,
    IContentStatusRegistry statuses,
    IAdminListRegistry lists,
    IContentStore contents,
    ITermStore terms,
    IUserDirectory users,
    IContentAuthorizer authorizer,
    IPermalinkRouter permalinks,
    AdminClock clock,
    IServiceProvider services,
    IStringLocalizer translator,
    ICommentStore? comments = null)
{
    private static readonly IReadOnlySet<string> EmptyColumns = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>核心批量操作的 ID。</summary>
    public static class Actions
    {
        /// <summary>移到回收站。</summary>
        public const string Trash = "trash";

        /// <summary>从回收站恢复（回草稿）。</summary>
        public const string Restore = "restore";

        /// <summary>彻底删除。</summary>
        public const string Delete = "delete";

        /// <summary>发布。</summary>
        public const string Publish = "publish";

        /// <summary>批量编辑（同 WordPress 的「批量编辑」，表单在列表顶上就地展开）。</summary>
        public const string Edit = "edit";

        /// <summary>清空回收站（同 WordPress 的 delete_all）。</summary>
        public const string EmptyTrash = "empty-trash";
    }

    /// <summary>组装。</summary>
    /// <param name="type">内容类型。</param>
    /// <param name="query">地址状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据；没有查看能力为 <see langword="null"/>。</returns>
    public async Task<ContentListModel?> LoadAsync(ContentTypeDefinition type, ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(query);
        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        var group = type.EffectiveCapabilityType;
        var editOthers = owned.Contains(Capabilities.Content(group, Capabilities.EditOthers));
        if (!editOthers && !owned.Contains(Capabilities.Content(group, Capabilities.Edit)))
        {
            return null;
        }

        var readPrivate = owned.Contains(Capabilities.Content(group, Capabilities.ReadPrivate));
        var sitePages = query.Path == AdminPaths.SiteEditorPages;
        var definition = await ActiveDefinitionAsync(type.Name, cancellationToken);
        var attached = taxonomies.All.Where(t => t.ShowInAdmin && t.AppliesTo(type)).ToList();

        // 基础查询：范围（自己的 / 全部）、搜索、作者、术语、插件筛选；状态与分页后面加
        var baseQuery = ContentQuery.For(type.Name) with { NoCache = true, Search = query.Search };
        if (!editOthers)
        {
            baseQuery = baseQuery with { AuthorId = admin.UserId ?? -1 };
        }
        else if (sitePages)
        {
            var authors = query.Values("author").Select(static value => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
                .Where(static id => id > 0).Distinct().Take(100).ToArray();
            baseQuery = query.Text("authorOperator") == "exclude"
                ? baseQuery with { ExcludeAuthorIds = authors }
                : baseQuery with { AuthorIds = authors };
        }
        else if (query.Author is { } author)
        {
            baseQuery = baseQuery with { AuthorId = author };
        }
        if (sitePages)
        {
            baseQuery = baseQuery with
            {
                PublicationFrom = DirectoryDate(query.Text("dateFrom"), end: false),
                PublicationUntil = DirectoryDate(query.Text("dateTo"), end: true),
            };
        }

        foreach (var taxonomy in attached)
        {
            if (query.Term(taxonomy.Name) is { } slug)
            {
                baseQuery = baseQuery.InTerm(taxonomy.Name, slug, includeChildren: taxonomy.Hierarchical);
            }
        }

        var activeFilters = new List<AdminListFilter>();
        if (definition is not null)
        {
            foreach (var id in query.Filters)
            {
                if (definition.Filters.FirstOrDefault(f => f.Id == id) is { } filter)
                {
                    activeFilters.Add(filter);
                    baseQuery = filter.Apply(baseQuery, services);
                }
            }
        }

        // 状态标签页：全部（不含回收站与看不了的私有）→ 各状态 → 回收站
        var counts = await contents.CountByStatusAsync(baseQuery, cancellationToken);
        var visibleStatuses = statuses.All.Where(s => s.Name != ContentStatus.Trashed && (s.Name != ContentStatus.Private || readPrivate)).ToList();
        var all = visibleStatuses.Sum(s => counts.GetValueOrDefault(s.Name));
        var current = query.Status;
        if (current is not null && current != ContentStatus.Trashed && visibleStatuses.All(s => s.Name != current))
        {
            current = null;
        }

        var tabQuery = sitePages ? ListQuery.Parse(query.Without(["pageStatus"])) : query;
        var tabs = new List<ContentStatusTab> { new(null, translator["PatternsPanel.All"].Value, all, tabQuery.With("status", null), current is null) };
        tabs.AddRange(visibleStatuses.Select(s => new ContentStatusTab(s.Name, StatusTabLabel(s), counts.GetValueOrDefault(s.Name), tabQuery.With("status", s.Name), current == s.Name)));
        tabs.Add(new ContentStatusTab(ContentStatus.Trashed, translator["Format.Trash"].Value, counts.GetValueOrDefault(ContentStatus.Trashed), tabQuery.With("status", ContentStatus.Trashed), current == ContentStatus.Trashed));
        var inTrash = current == ContentStatus.Trashed;

        // 排序与分页
        var (order, fieldOrder, numberOrder, sortKey, descending) = ParseOrder(query.Order, definition, type);
        if (sitePages)
        {
            order = SitePagesOrder(query, order);
        }
        var selectedStatuses = sitePages ? query.Values("pageStatus").ToHashSet(StringComparer.Ordinal) : [];
        var visibleNames = visibleStatuses.Select(static s => s.Name).ToArray();
        var matchingStatuses = visibleNames.Where(selectedStatuses.Contains).ToArray();
        var pageQuery = baseQuery with
        {
            Statuses = current is not null ? [current] : matchingStatuses.Length > 0 ? matchingStatuses : visibleNames,
            Page = query.Page,
            PageSize = query.PageSize,
            Order = order,
            OrderByField = fieldOrder,
            OrderByNumber = numberOrder,
        };
        var page = await contents.QueryAsync(pageQuery, cancellationToken);

        // 提前读取作者下拉与当前用户，供行作者展示与筛选芯片复用，避免 BuildRowsAsync 再次 ForIdsAsync 查同一批用户与角色
        IReadOnlyList<User> authorOptions = [];
        if (editOthers)
        {
            authorOptions = (await users.QueryAsync(new UserQuery { PageSize = 100, Order = UserOrder.DisplayName }, cancellationToken)).Items;
        }

        var knownAuthors = new Dictionary<long, User>(authorOptions.Count + 1);
        foreach (var authorOption in authorOptions)
        {
            knownAuthors[authorOption.Id] = authorOption;
        }

        if (await admin.GetUserAsync(cancellationToken) is { } currentUser)
        {
            knownAuthors.TryAdd(currentUser.Id, currentUser);
        }

        // 行：术语、作者、地址、能力、单元格
        var columns = BuildColumns(type, attached, definition, query, sortKey, descending);
        var expanded = await services.GetRequiredService<PostListMode>().ExpandedAsync(cancellationToken);
        var rows = await BuildRowsAsync(type, page.Items, columns, query, editOthers, owned.Contains(Capabilities.CommentsModerate), expanded, knownAuthors, cancellationToken);
        if (sitePages)
        {
            await LoadSitePagePropertiesAsync(type, query, rows, cancellationToken);
        }

        // 芯片与分类法下拉（多分类法一次批量预载，分层分类术语与未筛选到的扁平分类法按需裁剪，避免多余查询）
        var hiddenFilters = definition?.HiddenFilters ?? EmptyColumns;
        var filterableTaxonomies = attached.Where(t => (t.FilterInList ?? t.Hierarchical) && !hiddenFilters.Contains(t.Name)).ToList();
        var filterableTaxonomyNames = filterableTaxonomies.Select(static t => t.Name).ToHashSet(StringComparer.Ordinal);
        var hasEditableRows = !inTrash && rows.Any(static r => r.CanEdit);
        var preloadTaxonomies = attached
            .Where(t => filterableTaxonomyNames.Contains(t.Name) || (hasEditableRows && t.Hierarchical) || query.Term(t.Name) is not null)
            .Select(static t => t.Name)
            .ToArray();
        var chips = new List<ContentListChip>();
        var filterKeys = new List<string>();
        var taxonomyFilters = new List<ContentTaxonomyFilter>(filterableTaxonomies.Count);
        var controls = new List<ContentListFilterControl>();
        var termsByTaxonomy = preloadTaxonomies.Length == 0
            ? new Dictionary<string, IReadOnlyList<Term>>(StringComparer.Ordinal)
            : await terms.ForTaxonomiesAsync(preloadTaxonomies, TermQuery.MaxPageSize, hideEmpty: false, cancellationToken);
        foreach (var taxonomy in attached)
        {
            var options = termsByTaxonomy.GetValueOrDefault(taxonomy.Name) ?? [];
            var selected = query.Term(taxonomy.Name);
            filterKeys.Add("term." + taxonomy.Name);
            if (selected is not null)
            {
                var label = options.FirstOrDefault(t => t.Slug == selected)?.Name ?? selected;
                chips.Add(new ContentListChip(Label(taxonomy), label, query.With("term." + taxonomy.Name, null)));
            }

            if (filterableTaxonomyNames.Contains(taxonomy.Name))
            {
                var flattened = Flatten(options, taxonomy.Hierarchical);
                taxonomyFilters.Add(new ContentTaxonomyFilter(taxonomy, flattened, selected));
                var itemLabel = admin.Localize(taxonomy.PluginId, TermListService.Item(taxonomy));
                var emptyLabel = translator["ContentEdit.All", itemLabel].Value;
                controls.Add(new ContentListFilterControl(
                    taxonomy.Name,
                    "np-filter-" + taxonomy.Name,
                    "term." + taxonomy.Name,
                    Label(taxonomy),
                    translator["ContentList.FilterBy", itemLabel].Value,
                    emptyLabel,
                    emptyLabel,
                    flattened,
                    selected));
            }
        }

        filterKeys.Add("author");
        if (!sitePages && editOthers && query.Author is { } selectedAuthor)
        {
            var name = rows.FirstOrDefault(r => r.Content.AuthorId == selectedAuthor)?.AuthorName
                ?? knownAuthors.GetValueOrDefault(selectedAuthor)?.DisplayName
                ?? (await users.ForIdsAsync([selectedAuthor], cancellationToken)).Values.FirstOrDefault()?.DisplayName
                ?? selectedAuthor.ToString(CultureInfo.InvariantCulture);
            chips.Add(new ContentListChip(translator["Rows.Author"].Value, name, query.With("author", null)));
        }

        if (!sitePages && editOthers && authorOptions.Count > 1 && !hiddenFilters.Contains("author"))
        {
            controls.Add(new ContentListFilterControl(
                "author",
                "np-filter-author",
                "author",
                translator["Rows.Author"].Value,
                translator["ContentList.FilterByAuthor"].Value,
                translator["ContentList.AllAuthors"].Value,
                translator["ContentList.AllAuthors"].Value,
                [.. authorOptions.Select(static a => (a.Id.ToString(CultureInfo.InvariantCulture), a.DisplayName))],
                query.Author?.ToString(CultureInfo.InvariantCulture)));
        }

        filterKeys.Add("filter");
        foreach (var filter in activeFilters)
        {
            var chipKey = filter.Group is { } groupLabel ? admin.Localize(filter.PluginId, groupLabel) : translator["AuditLogPage.Filter"].Value;
            chips.Add(new ContentListChip(chipKey, admin.Localize(filter.PluginId, filter.Label), query.WithoutValue("filter", filter.Id)));
        }

        if (definition is not null)
        {
            var extraIndex = 0;
            foreach (var groupByKey in definition.Filters.GroupBy(static filter => (filter.Group, Plugin: filter.Group is null ? "" : filter.PluginId)))
            {
                if (groupByKey.Key.Group is { } rawGroup && hiddenFilters.Contains(rawGroup))
                {
                    continue;
                }

                var id = extraIndex == 0 ? "np-filter-extra" : FormattableString.Invariant($"np-filter-extra-{extraIndex}");
                extraIndex++;
                var label = groupByKey.Key.Group is { } raw ? admin.Localize(groupByKey.Key.Plugin, raw) : translator["ContentList.MoreFilters"].Value;
                var options = groupByKey.Select(f => (f.Id, admin.Localize(f.PluginId, f.Label))).ToArray();
                var selected = groupByKey.FirstOrDefault(f => query.Filters.Contains(f.Id))?.Id;
                controls.Add(new ContentListFilterControl(
                    groupByKey.Key.Group ?? "",
                    id,
                    "filter",
                    label,
                    label,
                    label,
                    translator["PatternsPanel.All"].Value,
                    options,
                    selected));
            }
        }

        var (primaryFilters, overflowFilters) = PartitionFilters(controls, definition?.PrimaryFilters ?? []);
        var overflowResetKeys = overflowFilters.Where(static c => c.Name != "filter").Select(static c => c.Name);
        var overflowResetValues = overflowFilters
            .Where(static c => c.Name == "filter" && c.Selected is not null)
            .Select(static c => ("filter", c.Selected!));
        var overflowResetUrl = query.WithoutValues(overflowResetKeys, overflowResetValues);

        // 快速编辑 / 批量编辑：本页有能编辑的行、不在回收站（同 WordPress：回收站里没有「快速编辑」与「编辑」）
        var canPublish = owned.Contains(Capabilities.Content(group, Capabilities.Publish));
        var quick = hasEditableRows
            ? await QuickEditOptionsAsync(type, attached, canPublish, editOthers ? authorOptions : [], termsByTaxonomy, cancellationToken)
            : null;

        var bulk = new List<(string Id, string Label, bool Danger)>();
        if (inTrash)
        {
            bulk.Add((Actions.Restore, translator["DiagnosticsPage.Restore"].Value, false));
            bulk.Add((Actions.Delete, translator["Mediapicker.DeletePermanently"].Value, true));
        }
        else
        {
            if (quick is not null)
            {
                bulk.Add((Actions.Edit, translator["ContentList.BulkEdit"].Value, false));
            }

            if (canPublish)
            {
                bulk.Add((Actions.Publish, translator["Content.Publish"].Value, false));
            }

            bulk.Add((Actions.Trash, translator["PostSummary.MoveToTrash"].Value, false));
        }

        if (definition is not null)
        {
            foreach (var action in definition.BulkActions)
            {
                if (action.Capability is null || owned.Contains(action.Capability))
                {
                    bulk.Add(("bulk:" + action.Id, admin.Localize(action.PluginId, action.Label), action.Danger));
                }
            }
        }

        return new ContentListModel
        {
            Expanded = expanded,
            Type = type,
            Query = query,
            Tabs = tabs,
            Taxonomies = taxonomyFilters,
            Filters = definition is null ? [] : [.. definition.Filters.Select(f => f with
            {
                Label = admin.Localize(f.PluginId, f.Label),
                Group = f.Group is { } group ? admin.Localize(f.PluginId, group) : null,
            })],
            Authors = authorOptions,
            Chips = chips,
            ClearUrl = query.Without(filterKeys),
            PrimaryFilters = primaryFilters,
            OverflowFilters = overflowFilters,
            OverflowResetUrl = overflowResetUrl,
            Columns = columns,
            DefaultHiddenColumns = definition?.DefaultHiddenColumns ?? EmptyColumns,
            Rows = rows,
            Page = page,
            CanCreate = owned.Contains(Capabilities.Content(group, Capabilities.Create)),
            InTrash = inTrash,
            BulkActions = bulk,
            QuickEdit = quick,
            CanEmptyTrash = inTrash && page.Total > 0 && rows.Any(static r => r.CanDelete),
        };
    }

    private DateTimeOffset? DirectoryDate(string? value, bool end)
    {
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
            date.Year is < 2 or > 9998)
        {
            return null;
        }
        var local = (end ? date.AddDays(1) : date).ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, clock.Zone.GetUtcOffset(local));
    }

    private static ContentOrder SitePagesOrder(ListQuery query, ContentOrder fallback)
    {
        var descending = query.Text("direction") == "desc";
        return query.Text("sortBy") switch
        {
            "title" => descending ? ContentOrder.TitleDescending : ContentOrder.TitleAscending,
            "published" => descending ? ContentOrder.PublishedDescending : ContentOrder.PublishedAscending,
            "updated" => descending ? ContentOrder.UpdatedDescending : ContentOrder.UpdatedAscending,
            "slug" => descending ? ContentOrder.SlugDescending : ContentOrder.SlugAscending,
            "author" => descending ? ContentOrder.AuthorDescending : ContentOrder.AuthorAscending,
            "parent" => descending ? ContentOrder.ParentDescending : ContentOrder.ParentAscending,
            "discussion" => descending ? ContentOrder.DiscussionDescending : ContentOrder.DiscussionAscending,
            _ => fallback,
        };
    }

    private async Task LoadSitePagePropertiesAsync(ContentTypeDefinition type, ListQuery query, List<ContentListRow> rows, CancellationToken cancellationToken)
    {
        var properties = query.Values("property");
        if (rows.Count == 0 || properties.Count == 0)
        {
            return;
        }
        IReadOnlyList<FeaturedImage?>? featuredImages = null;
        if (properties.Contains("image"))
        {
            var items = rows.Select(static row => row.Content).ToArray();
            if (services.GetService<IFeaturedImageResolver>() is { } resolver)
            {
                featuredImages = await resolver.ResolveManyAsync(items, cancellationToken: cancellationToken);
            }
            else
            {
                var media = services.GetService<IMediaLibrary>();
                var images = media is not null
                    ? await media.ForIdsAsync(items.Select(static c => c.FeaturedMediaId).OfType<long>().Distinct().ToArray(), cancellationToken)
                    : null;
                featuredImages = [.. items.Select(c => FeaturedImage.From(c, c.FeaturedMediaId is { } id ? images?.GetValueOrDefault(id) : null, media is null ? null : media.UrlFor))];
            }
        }
        var parents = new Dictionary<long, string>();
        if (properties.Contains("parent"))
        {
            var ids = rows.Select(static row => row.Content.ParentId).OfType<long>().Distinct().ToArray();
            if (ids.Length > 0)
            {
                var page = await contents.QueryAsync(ContentQuery.For(type.Name) with { Ids = ids, PageSize = ids.Length, NoCache = true }, cancellationToken);
                foreach (var parent in page.Items)
                {
                    if (await authorizer.CanAsync(admin.Principal, ContentOperation.Read, parent, cancellationToken))
                    {
                        parents[parent.Id] = parent.Title;
                    }
                }
            }
        }
        var notes = properties.Contains("notes") && type.Has(ContentFeature.EditorNotes) && services.GetService<IEditorNoteStore>() is { } store
            ? await store.CountThreadsAsync(rows.Where(static row => row.CanEdit).Select(static row => row.Content.Id).ToArray(), cancellationToken)
            : null;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var cells = new Dictionary<string, string?>(row.Cells, StringComparer.Ordinal);
            cells["site-image"] = featuredImages?[i]?.Url;
            cells["site-parent"] = row.Content.ParentId is { } parent ? parents.GetValueOrDefault(parent) : null;
            cells["site-notes"] = row.CanEdit && notes is not null ? notes.GetValueOrDefault(row.Content.Id).ToString(CultureInfo.InvariantCulture) : null;
            rows[i] = row with { Cells = cells };
        }
    }

    /// <summary>快速编辑保存后重画的那一行（WordPress 的 inline-save 回一行 <c>tr</c>）：列与地址照列表页的算法。</summary>
    /// <param name="type">内容类型。</param>
    /// <param name="query">列表页当前的地址状态（行里的筛选链接用它）。</param>
    /// <param name="content">内容。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>列、那一行与缺省隐藏的列 ID；没有查看能力为 <see langword="null"/>。</returns>
    public async Task<(IReadOnlyList<ContentListColumn> Columns, ContentListRow Row, IReadOnlySet<string> DefaultHiddenColumns)?> LoadRowAsync(ContentTypeDefinition type, ListQuery query, Content content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(content);
        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        var group = type.EffectiveCapabilityType;
        var editOthers = owned.Contains(Capabilities.Content(group, Capabilities.EditOthers));
        if (!editOthers && !owned.Contains(Capabilities.Content(group, Capabilities.Edit)))
        {
            return null;
        }

        var definition = await ActiveDefinitionAsync(type.Name, cancellationToken);
        var attached = taxonomies.All.Where(t => t.ShowInAdmin && t.AppliesTo(type)).ToList();
        var (_, _, _, sortKey, descending) = ParseOrder(query.Order, definition, type);
        var columns = BuildColumns(type, attached, definition, query, sortKey, descending);
        var expanded = await services.GetRequiredService<PostListMode>().ExpandedAsync(cancellationToken);
        var knownAuthors = new Dictionary<long, User>(1);
        if (await admin.GetUserAsync(cancellationToken) is { } currentUser)
        {
            knownAuthors[currentUser.Id] = currentUser;
        }

        var rows = await BuildRowsAsync(type, [content], columns, query, editOthers, owned.Contains(Capabilities.CommentsModerate), expanded, knownAuthors, cancellationToken);
        return (columns, rows[0], definition?.DefaultHiddenColumns ?? EmptyColumns);
    }

    private async Task<List<ContentListRow>> BuildRowsAsync(ContentTypeDefinition type, IReadOnlyList<Content> items, IReadOnlyList<ContentListColumn> columns, ListQuery query, bool editOthers, bool canModerateComments, bool expanded, Dictionary<long, User> preloadedAuthors, CancellationToken cancellationToken)
    {
        var ids = items.Select(static c => c.Id).ToList();
        var commentCounts = comments is not null && ids.Count > 0 && columns.Any(static c => c.Kind == ContentColumnKind.Comments)
            ? await comments.CountsAsync(ids, cancellationToken)
            : null;
        var termsByContent = ids.Count == 0 ? new Dictionary<long, IReadOnlyDictionary<string, IReadOnlyList<Term>>>() : await terms.ForContentsAsync(ids, cancellationToken);
        var missingAuthorIds = items.Where(static c => c.AuthorId is not null).Select(static c => c.AuthorId!.Value).Distinct().Where(id => !preloadedAuthors.ContainsKey(id)).ToList();
        var fetchedAuthors = missingAuthorIds.Count == 0 ? null : await users.ForIdsAsync(missingAuthorIds, cancellationToken);
        var rows = new List<ContentListRow>(items.Count);
        foreach (var content in items)
        {
            var cells = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var column in columns)
            {
                if (column.Kind == ContentColumnKind.Field && column.Column?.Field is { } field)
                {
                    cells[column.Id] = content.Fields.TryGetValue(field, out var value) ? FormatField(value, translator) : null;
                }
                else if (column.Kind == ContentColumnKind.Computed && column.Column?.Render is { } render)
                {
                    cells[column.Id] = await render(new AdminCellContext(content, services, cancellationToken));
                }
            }

            User? author = null;
            if (content.AuthorId is { } authorId)
            {
                if (!preloadedAuthors.TryGetValue(authorId, out author) && fetchedAuthors is not null)
                {
                    fetchedAuthors.TryGetValue(authorId, out author);
                }
            }
            var rowTerms = termsByContent.GetValueOrDefault(content.Id) ?? new Dictionary<string, IReadOnlyList<Term>>(StringComparer.Ordinal);
            var canEdit = await authorizer.CanAsync(admin.Principal, ContentOperation.Edit, content, cancellationToken);
            var locked = content.IsProtected && (services.GetService<IContentPasswordGate>()?.IsLocked(content) ?? true);
            var showExpanded = expanded && !type.Has(ContentFeature.Hierarchy);
            var showTitle = !expanded && content.Title.Length == 0 && !locked;
            var canReadExcerpt = (showExpanded || showTitle) && await authorizer.CanAsync(admin.Principal, ContentOperation.Read, content, cancellationToken);
            rows.Add(new ContentListRow
            {
                Content = content,
                CommentCount = commentCounts?.GetValueOrDefault(content.Id) ?? 0,
                CanModerateComments = canModerateComments,
                AuthorName = author?.DisplayName,
                AuthorUrl = author is null || !editOthers ? null : query.With("author", author.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                Terms = rowTerms,
                Url = content.Status == ContentStatus.Published && type.IsPublic ? permalinks.PermalinkFor(content) : null,
                PreviewUrl = canEdit && type.IsPublic && content.Status is ContentStatus.Draft or ContentStatus.Pending or ContentStatus.Scheduled or ContentStatus.Private ? ContentPreview.Path(content.Id) : null,
                States = DescribeStates(content, translator),
                Date = DescribeDate(content, translator),
                CanEdit = canEdit,
                ShowExpandedExcerpt = showExpanded && canReadExcerpt,
                ShowTitleExcerpt = showTitle && canReadExcerpt,
                ProtectedExcerpt = locked,
                CanDelete = await authorizer.CanAsync(admin.Principal, ContentOperation.Delete, content, cancellationToken),
                CanPublish = query.Path == AdminPaths.SiteEditorPages && content.Status is not (ContentStatus.Published or ContentStatus.Trashed)
                    && await authorizer.CanAsync(admin.Principal, ContentOperation.Publish, content, cancellationToken),
                Cells = cells,
                Inline = canEdit && content.Status != ContentStatus.Trashed ? InlineData(content, rowTerms) : null,
            });
        }

        return rows;
    }

    /// <summary>一行的快速编辑值（同 WordPress get_inline_data()）：标题、别名、状态、日期的年月日时分、作者、密码、置顶、允许评论、父级、排序、模板、术语、版本号。</summary>
    private string InlineData(Content content, IReadOnlyDictionary<string, IReadOnlyList<Term>> rowTerms)
    {
        var local = clock.Local(content.PublishedAt ?? content.UpdatedAt);
        var i = System.Globalization.CultureInfo.InvariantCulture;
        using var buffer = new MemoryStream();
        using (var json = new System.Text.Json.Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("title", content.Title);
            json.WriteString("slug", content.Slug);
            json.WriteString("status", content.Status);
            json.WriteString("aa", local.ToString("yyyy", i));
            json.WriteString("mm", local.ToString("MM", i));
            json.WriteString("jj", local.ToString("dd", i));
            json.WriteString("hh", local.ToString("HH", i));
            json.WriteString("mn", local.ToString("mm", i));
            json.WriteString("author", content.AuthorId?.ToString(i) ?? "");
            json.WriteString("password", content.Password ?? "");
            json.WriteBoolean("sticky", content.Sticky);
            json.WriteBoolean("commentsOpen", content.CommentsOpen);
            json.WriteString("parent", content.ParentId?.ToString(i) ?? "");
            json.WriteString("order", content.SortOrder.ToString(i));
            json.WriteString("template", content.Template ?? "");
            json.WriteNumber("version", content.Version);
            json.WriteStartObject("terms");
            foreach (var (taxonomyName, list) in rowTerms)
            {
                if (taxonomies.Find(taxonomyName) is { Hierarchical: true })
                {
                    json.WriteStartArray(taxonomyName);
                    foreach (var term in list)
                    {
                        json.WriteStringValue(term.Id.ToString(i));
                    }

                    json.WriteEndArray();
                }
                else
                {
                    // 不分层的写成标签框里的样子（WordPress 中文的分隔符是「、」）
                    json.WriteString(taxonomyName, string.Join(translator.TranslateContext("列表分隔符", "AdminNotice.Label"), list.Select(static t => t.Name)));
                }
            }

            json.WriteEndObject();
            json.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private async Task<ContentQuickEditOptions> QuickEditOptionsAsync(ContentTypeDefinition type, List<TaxonomyDefinition> attached, bool canPublish, IReadOnlyList<User> authors, IReadOnlyDictionary<string, IReadOnlyList<Term>> preloadedTerms, CancellationToken cancellationToken)
    {
        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        var panels = new List<ContentQuickEditTaxonomy>(attached.Count);
        foreach (var taxonomy in attached)
        {
            var canAssign = owned.Contains(Capabilities.Terms(taxonomy.Name, Capabilities.Assign)) || owned.Contains(Capabilities.Terms(taxonomy.Name, Capabilities.Manage));
            IReadOnlyList<(Term, int)> tree = [];
            if (taxonomy.Hierarchical)
            {
                var all = preloadedTerms.TryGetValue(taxonomy.Name, out var preloaded)
                    ? preloaded
                    : (await terms.QueryAsync(new TermQuery { Taxonomy = taxonomy.Name, PageSize = TermQuery.MaxPageSize, Order = TermOrder.Name }, cancellationToken)).Items;
                tree = TermListService.Arrange(all, hierarchical: true);
            }

            panels.Add(new ContentQuickEditTaxonomy(taxonomy, canAssign, tree));
        }

        // 父级：同 WordPress wp_dropdown_pages，按树排、每层缩进；脚本打开某一行时把它自己和它的子孙去掉
        var parents = new List<(string, string, int)>();
        if (type.Supports.HasFlag(ContentFeature.Hierarchy))
        {
            var page = await contents.QueryAsync(new ContentQuery { Types = [type.Name], Statuses = [.. ContentStatus.All.Where(static s => s != ContentStatus.Trashed)], PageSize = 200, Order = ContentOrder.TitleAscending, NoCache = true }, cancellationToken);
            var byParent = page.Items.GroupBy(static c => c.ParentId ?? 0).ToDictionary(static g => g.Key, static g => g.ToList());
            var seen = new HashSet<long>();
            void Walk(long parent, int level)
            {
                if (!byParent.TryGetValue(parent, out var children))
                {
                    return;
                }

                foreach (var child in children)
                {
                    if (seen.Add(child.Id))
                    {
                        parents.Add((child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), string.IsNullOrEmpty(child.Title) ? translator["PublishPanel.NoTitle"].Value : child.Title, level));
                        Walk(child.Id, level + 1);
                    }
                }
            }

            Walk(0, 0);
            foreach (var orphan in page.Items.Where(c => !seen.Contains(c.Id)))
            {
                parents.Add((orphan.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), string.IsNullOrEmpty(orphan.Title) ? translator["PublishPanel.NoTitle"].Value : orphan.Title, 0));
            }
        }

        // 模板：主题给这个类型声明的自定义模板（同 WordPress 的 get_page_templates()）；一个都没有就不出「模板」这一项
        IReadOnlyList<ContentTemplate> templates = type.IsPublic && services.GetService<IContentTemplates>() is { } catalog
            ? await catalog.ForTypeAsync(type.Name, cancellationToken)
            : [];

        return new ContentQuickEditOptions
        {
            CanPublish = canPublish,
            // 同 WordPress 的 display_name_with_login：「显示名（登录名）」
            Authors = type.Supports.HasFlag(ContentFeature.Author) ? [.. authors.Select(u => new NpOption(u.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), translator["Supports.Label", u.DisplayName, u.UserName].Value))] : [],
            Parents = parents,
            Templates = [.. templates.Select(t => new NpOption(t.Name, translator[t.Title].Value))],
            Taxonomies = panels,
            HasTitle = type.Supports.HasFlag(ContentFeature.Title),
            HasSlug = type.IsPublic,
            HasAuthor = type.Supports.HasFlag(ContentFeature.Author) && authors.Count > 0,
            HasParent = type.Supports.HasFlag(ContentFeature.Hierarchy),
            HasOrder = type.Supports.HasFlag(ContentFeature.Ordering),
            HasPassword = type.IsPublic,
            HasSticky = type.Supports.HasFlag(ContentFeature.Sticky) && canPublish,
            HasComments = type.Supports.HasFlag(ContentFeature.Comments),
        };
    }

    private async ValueTask<AdminListDefinition?> ActiveDefinitionAsync(string type, CancellationToken cancellationToken)
    {
        var definition = lists.Find(type);
        if (definition is null || definition.Columns.All(static column => column.Available is null))
            return definition;

        var columns = new List<AdminListColumn>(definition.Columns.Count);
        foreach (var column in definition.Columns)
        {
            if (column.Available is null || await column.Available(services, cancellationToken))
                columns.Add(column);
        }
        return definition with { Columns = columns };
    }

    private List<ContentListColumn> BuildColumns(ContentTypeDefinition type, List<TaxonomyDefinition> attached, AdminListDefinition? definition, ListQuery query, string? sortKey, bool descending)
    {
        var hidden = definition?.HiddenColumns ?? new HashSet<string>(StringComparer.Ordinal);
        var columns = new List<ContentListColumn>();
        if (type.Has(ContentFeature.Author) && !hidden.Contains("author"))
        {
            columns.Add(new ContentListColumn("author", translator["Rows.Author"].Value, AdminAlign.Start, null, null, null, ContentColumnKind.Author));
        }

        foreach (var taxonomy in attached)
        {
            if (!hidden.Contains(taxonomy.Name))
            {
                columns.Add(new ContentListColumn(taxonomy.Name, Label(taxonomy), AdminAlign.Start, null, null, null, ContentColumnKind.Taxonomy, taxonomy));
            }
        }

        if (definition is not null)
        {
            foreach (var column in definition.Columns.Where(c => !c.Hidden && !hidden.Contains(c.Id)).OrderBy(static c => c.Order))
            {
                var key = column.NumberOrder is not null ? "computed:" + column.Id
                    : column.Field is { } field && column.Sortable && type.Field(field)?.Indexed == true ? "field:" + field : null;
                columns.Add(new ContentListColumn(column.Id, admin.Localize(column.PluginId, column.Label), column.Align, key, SortUrl(query, key, sortKey, descending), Sorted(key, sortKey, descending), column.Field is null ? ContentColumnKind.Computed : ContentColumnKind.Field, Column: column));
            }
        }

        if (comments is not null && type.Has(ContentFeature.Comments) && !hidden.Contains("comments")
            && definition?.Columns.Any(static c => c.Id == "comments") != true && !columns.Any(static c => c.Id == "comments"))
        {
            columns.Add(new ContentListColumn("comments", translator["Rows.Comment"].Value, AdminAlign.Start, null, null, null, ContentColumnKind.Comments));
        }

        if (!hidden.Contains("date"))
        {
            columns.Add(new ContentListColumn("date", translator["DateTimePicker.Date"].Value, AdminAlign.Start, "published", SortUrl(query, "published", sortKey, descending), Sorted("published", sortKey, descending), ContentColumnKind.Date));
        }

        return columns;
    }

    /// <summary>标题列的排序地址与状态（标题列由页面自己画）。</summary>
    /// <param name="query">地址状态。</param>
    /// <returns>地址与当前方向。</returns>
    public static (string Url, string? Sorted) TitleSort(ListQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (_, _, _, sortKey, descending) = ParseOrder(query.Order, null, null);
        return (SortUrl(query, "title", sortKey, descending)!, Sorted("title", sortKey, descending));
    }

    private static string? SortUrl(ListQuery query, string? key, string? currentKey, bool descending)
    {
        if (key is null)
        {
            return null;
        }

        // 再点一次就反向；缺省方向：标题正序，其余倒序
        var nextDescending = key == currentKey ? !descending : key != "title";
        return query.With("order", (nextDescending ? "-" : "") + key);
    }

    private static string? Sorted(string? key, string? currentKey, bool descending) => key is not null && key == currentKey ? (descending ? "desc" : "asc") : null;

    private static (ContentOrder Order, FieldOrder? FieldOrder, ContentNumericOrder? NumberOrder, string? Key, bool Descending) ParseOrder(string? raw, AdminListDefinition? definition, ContentTypeDefinition? type)
    {
        var value = raw;
        var descending = true;
        if (string.IsNullOrEmpty(value) && definition?.DefaultSort is { } sort)
        {
            value = (sort.Descending ? "-" : "") + (sort.Field is "published" or "updated" or "title" ? sort.Field : "field:" + sort.Field);
        }

        if (string.IsNullOrEmpty(value))
        {
            return (ContentOrder.PublishedDescending, null, null, "published", true);
        }

        if (value.StartsWith('-'))
        {
            value = value[1..];
        }
        else
        {
            descending = false;
        }

        if (value.StartsWith("field:", StringComparison.Ordinal))
        {
            var field = value["field:".Length..];
            if (type is not null && type.Field(field)?.Indexed != true)
            {
                return (ContentOrder.PublishedDescending, null, null, "published", true);
            }

            return (ContentOrder.PublishedDescending, new FieldOrder(field, descending), null, value, descending);
        }

        if (value.StartsWith("computed:", StringComparison.Ordinal))
        {
            var id = value["computed:".Length..];
            var column = definition?.Columns.FirstOrDefault(column => !column.Hidden && column.Id == id);
            if (column?.NumberOrder is { } order && definition!.HiddenColumns.Contains(id) == false)
                return (ContentOrder.PublishedDescending, null, order with { Descending = descending }, value, descending);
            return (ContentOrder.PublishedDescending, null, null, "published", true);
        }

        return value switch
        {
            "updated" => (ContentOrder.UpdatedDescending, null, null, "updated", true),
            "title" => (descending ? ContentOrder.TitleDescending : ContentOrder.TitleAscending, null, null, "title", descending),
            _ => (descending ? ContentOrder.PublishedDescending : ContentOrder.PublishedAscending, null, null, "published", descending),
        };
    }

    private string StatusTabLabel(ContentStatusDefinition status) => ContentStatus.All.Contains(status.Name, StringComparer.Ordinal)
        ? DescribeStatus(status.Name, translator)?.Label ?? translator["PublishPanel.Published"].Value
        : admin.Localize(status.PluginId, status.Label);

    /// <summary>状态的标签、色调与图标；已发布为 <see langword="null"/>（列表里不标）。</summary>
    /// <param name="status">状态。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>标签、色调、图标。</returns>
    internal static (string Label, NpTone Tone, string? Icon)? DescribeStatus(string status, IStringLocalizer translator) => status switch
    {
        ContentStatus.Published => null,
        ContentStatus.Pending => (translator["Format.PendingReview"].Value, NpTone.Warning, null),
        ContentStatus.Scheduled => (translator["ExportPage.Scheduled"].Value, NpTone.Info, "clock"),
        ContentStatus.Private => (translator["Format.Private"].Value, NpTone.Neutral, "lock"),
        ContentStatus.Trashed => (translator["Format.Trash"].Value, NpTone.Neutral, "trash"),
        ContentStatus.Draft => (translator["Format.Draft"].Value, NpTone.Neutral, null),
        _ => (status, NpTone.Neutral, null),
    };

    /// <summary>标题后面的标注（照 WordPress get_post_states 的顺序与文案）：密码保护 → 状态 → 置顶。</summary>
    /// <param name="content">内容。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>标注，一个也没有就是空。</returns>
    internal static IReadOnlyList<string> DescribeStates(Content content, IStringLocalizer translator)
    {
        ArgumentNullException.ThrowIfNull(content);
        var states = new List<string>(3);
        if (content.IsProtected)
        {
            states.Add(translator["Format.PasswordProtected"].Value);
        }

        if (DescribeStatus(content.Status, translator) is { } status)
        {
            states.Add(status.Label);
        }

        if (content.Sticky)
        {
            states.Add(translator["Rows.Sticky"].Value);
        }

        return states;
    }

    private static (string Label, DateTimeOffset Time) DescribeDate(Content content, IStringLocalizer translator) => content.Status switch
    {
        ContentStatus.Published when content.PublishedAt is { } at => (translator["PublishPanel.Published"].Value, at),
        ContentStatus.Scheduled when content.PublishedAt is { } at => (translator["ContentList.ScheduledFor"].Value, at),
        ContentStatus.Pending => (translator["CommentList.SubmittedOn"].Value, content.UpdatedAt),
        _ => (translator["ContentList.LastModified"].Value, content.UpdatedAt),
    };

    private string Label(TaxonomyDefinition taxonomy) => string.IsNullOrEmpty(taxonomy.Label) ? taxonomy.Name : admin.Localize(taxonomy.PluginId, taxonomy.Label);

    private static List<(string Slug, string Label)> Flatten(IReadOnlyList<Term> all, bool hierarchical)
    {
        if (!hierarchical)
        {
            return [.. all.Select(static t => (t.Slug, t.Name))];
        }

        var result = new List<(string Slug, string Label)>();
        var byParent = all.GroupBy(static t => t.ParentId ?? 0).ToDictionary(static g => g.Key, static g => g.ToList());
        void Walk(long parent, int depth)
        {
            if (!byParent.TryGetValue(parent, out var children))
            {
                return;
            }

            foreach (var term in children.OrderBy(static t => t.Name, StringComparer.Ordinal))
            {
                result.Add((term.Slug, new string('　', depth) + term.Name)); // i18n: ignore（全角空格只是缩进）
                Walk(term.Id, depth + 1);
            }
        }

        Walk(0, 0);
        // 父术语不在列表里的（分页截断）兜底排在最后
        foreach (var term in all.Where(t => !result.Any(r => r.Slug == t.Slug)))
        {
            result.Add((term.Slug, term.Name));
        }

        return result;
    }

    private static (IReadOnlyList<ContentListFilterControl> Primary, IReadOnlyList<ContentListFilterControl> Overflow) PartitionFilters(
        List<ContentListFilterControl> controls,
        IReadOnlyList<string> explicitPrimary)
    {
        const int maxInlineWithoutOverflow = 3;
        const int defaultPrimaryWhenOverflowing = 2;
        const int maxExplicitPrimaryFilters = 3;

        if (controls.Count == 0)
        {
            return ([], []);
        }

        if (explicitPrimary.Count > 0)
        {
            var picked = new HashSet<int>();
            var primary = new List<ContentListFilterControl>(Math.Min(maxExplicitPrimaryFilters, controls.Count));
            foreach (var key in explicitPrimary)
            {
                if (primary.Count >= maxExplicitPrimaryFilters)
                {
                    break;
                }

                for (var i = 0; i < controls.Count; i++)
                {
                    if (!picked.Contains(i) && string.Equals(controls[i].Key, key, StringComparison.Ordinal))
                    {
                        picked.Add(i);
                        primary.Add(controls[i]);
                        break;
                    }
                }
            }

            if (primary.Count > 0)
            {
                var overflow = new List<ContentListFilterControl>(controls.Count - primary.Count);
                for (var i = 0; i < controls.Count; i++)
                {
                    if (!picked.Contains(i))
                    {
                        overflow.Add(controls[i]);
                    }
                }

                return (primary, overflow);
            }
        }

        if (controls.Count <= maxInlineWithoutOverflow)
        {
            return (controls, []);
        }

        return ([.. controls.Take(defaultPrimaryWhenOverflowing)], [.. controls.Skip(defaultPrimaryWhenOverflowing)]);
    }

    private static string? FormatField(System.Text.Json.JsonElement value, IStringLocalizer translator) => value.ValueKind switch
    {
        System.Text.Json.JsonValueKind.String => value.GetString(),
        System.Text.Json.JsonValueKind.Number => value.GetRawText(),
        System.Text.Json.JsonValueKind.True => translator["ContentList.Yes"].Value,
        System.Text.Json.JsonValueKind.False => translator["DiagnosticsPage.No"].Value,
        System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined => null,
        System.Text.Json.JsonValueKind.Array => string.Join(translator.TranslateContext("列表分隔符", "AdminNotice.Label"), value.EnumerateArray().Select(static e => e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString() : e.GetRawText())),
        _ => value.GetRawText(),
    };
}
