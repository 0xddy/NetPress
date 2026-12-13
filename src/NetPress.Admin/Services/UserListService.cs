using System.Globalization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Hooks;
using NetPress.Media;
using NetPress.UI;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>用户列表列的种类。</summary>
public enum UserListColumnKind
{
    /// <summary>用户 ID。</summary>
    Id,

    /// <summary>显示名称。</summary>
    DisplayName,

    /// <summary>邮箱。</summary>
    Email,

    /// <summary>角色。</summary>
    Role,

    /// <summary>注册时间。</summary>
    Registered,

    /// <summary>最后登录时间。</summary>
    LastLogin,

    /// <summary>最后登录 IP。</summary>
    LastLoginIp,

    /// <summary>插件计算列。</summary>
    Plugin,
}

/// <summary>用户列表可开关的表格列。</summary>
/// <param name="Id">列 ID（核心短名或 <c>{PluginId}.{Id}</c>）。</param>
/// <param name="Label">本地化后的列标题。</param>
/// <param name="Align">对齐方式。</param>
/// <param name="SortKey">排序键；不可排序为 <see langword="null"/>。</param>
/// <param name="SortUrl">点击切换排序后的地址；不可排序为 <see langword="null"/>。</param>
/// <param name="Sorted">当前排序方向：<c>asc</c>、<c>desc</c> 或 <see langword="null"/>。</param>
/// <param name="Kind">列种类。</param>
/// <param name="DefaultHidden">未保存显示选项时是否默认隐藏。</param>
/// <param name="NumberOrder">插件数值排序定义。</param>
public sealed record UserListColumn(
    string Id,
    string Label,
    AdminAlign Align,
    string? SortKey,
    string? SortUrl,
    string? Sorted,
    UserListColumnKind Kind,
    bool DefaultHidden = false,
    UserNumericOrder? NumberOrder = null);

/// <summary>已校验和本地化的插件单元格数据。</summary>
/// <param name="Text">主显示文本。</param>
/// <param name="Secondary">可选副文案。</param>
/// <param name="Badge">可选徽章文字。</param>
/// <param name="BadgeTone">徽章色调。</param>
/// <param name="Url">已通过安全校验的站内链接。</param>
public sealed record UserListCell(
    string Text,
    string? Secondary,
    string? Badge,
    NpTone BadgeTone,
    string? Url);

/// <summary>用户列表的一行视图数据。</summary>
/// <param name="User">用户实体。</param>
/// <param name="AvatarUrl">头像缩略图地址。</param>
/// <param name="Cells">插件计算列单元格映射（完整列 ID 到单元格）。</param>
/// <param name="Actions">插件扩展行操作。</param>
public sealed record UserListRow(
    User User,
    string? AvatarUrl,
    IReadOnlyDictionary<string, UserListCell> Cells,
    IReadOnlyList<ResolvedUserAdminAction> Actions);

/// <summary>用户列表顶栏的一个分组下拉筛选控件。</summary>
/// <param name="Key">筛选参数键（<c>uf.{PluginId}.{GroupId}</c>）。</param>
/// <param name="Id">HTML 控件 ID。</param>
/// <param name="Name">查询参数名。</param>
/// <param name="Label">浮层内的可见标签。</param>
/// <param name="AccessibleLabel">工具栏内的读屏标签。</param>
/// <param name="EmptyLabel">未选值时的首位选项文案。</param>
/// <param name="Options">可选项（值与显示文案）。</param>
/// <param name="Selected">当前选中的选项值。</param>
public sealed record UserListFilterControl(
    string Key,
    string Id,
    string Name,
    string Label,
    string AccessibleLabel,
    string EmptyLabel,
    IReadOnlyList<(string Value, string Label)> Options,
    string? Selected);

/// <summary>已选中的用户筛选芯片。</summary>
/// <param name="Key">分组名。</param>
/// <param name="Value">选项名。</param>
/// <param name="RemoveUrl">移除该筛选后的地址。</param>
public sealed record UserListChip(string Key, string Value, string RemoveUrl);

/// <summary>后台用户列表页的数据模型。</summary>
public sealed record UserListModel
{
    /// <summary>已规范化并剥离未授权扩展参数后的地址状态。</summary>
    public required ListQuery Query { get; init; }

    /// <summary>分页结果。</summary>
    public required UserPage Page { get; init; }

    /// <summary>站点全部角色。</summary>
    public required IReadOnlyList<Role> Roles { get; init; }

    /// <summary>可切换列（不含主列用户名和复选框列）。</summary>
    public required IReadOnlyList<UserListColumn> Columns { get; init; }

    /// <summary>首次进入未保存显示选项时默认隐藏的列 ID。</summary>
    public required IReadOnlySet<string> DefaultHiddenColumns { get; init; }

    /// <summary>当前页渲染行。</summary>
    public required IReadOnlyList<UserListRow> Rows { get; init; }

    /// <summary>按角色筛选视图链接。</summary>
    public required IReadOnlyList<NpViewLink> Views { get; init; }

    /// <summary>平铺在工具栏主行的分组筛选。</summary>
    public required IReadOnlyList<UserListFilterControl> PrimaryFilters { get; init; }

    /// <summary>收纳进「更多筛选」浮层的分组筛选。</summary>
    public required IReadOnlyList<UserListFilterControl> OverflowFilters { get; init; }

    /// <summary>重置全部折叠筛选后的地址。</summary>
    public required string OverflowResetUrl { get; init; }

    /// <summary>当前生效的插件筛选芯片。</summary>
    public required IReadOnlyList<UserListChip> Chips { get; init; }

    /// <summary>清除全部插件筛选后的地址。</summary>
    public required string ClearFiltersUrl { get; init; }

    /// <summary>用户名列点击排序后的地址。</summary>
    public required string UsernameSortUrl { get; init; }

    /// <summary>用户名列当前排序方向：<c>asc</c> / <c>desc</c> / <see langword="null"/>。</summary>
    public string? UsernameSorted { get; init; }

    /// <summary>是否可新建用户。</summary>
    public bool CanCreate { get; init; }

    /// <summary>是否可编辑用户。</summary>
    public bool CanEdit { get; init; }

    /// <summary>是否可删除用户。</summary>
    public bool CanDelete { get; init; }

    /// <summary>是否可变更用户角色。</summary>
    public bool CanPromote { get; init; }

    /// <summary>当插件筛选或排序执行失败时的错误提示；非空时已返回安全空页并禁止批量操作。</summary>
    public string? QueryError { get; init; }

    /// <summary>清除错误条件的链接。</summary>
    public string? ClearErrorUrl { get; init; }

    /// <summary>清除错误条件的按钮文案。</summary>
    public string? ClearErrorLabel { get; init; }

    /// <summary>部分插件计算列加载失败时的提示标记。</summary>
    public bool HasPartialPluginError { get; init; }
}

/// <summary>组装后台用户列表页：权限边界、插件列声明、插件分组筛选、服务端分页/排序与批量加载。请求作用域。</summary>
public sealed class UserListService(
    AdminContext admin,
    IUserDirectory users,
    IRoleDirectory roles,
    IMediaLibrary media,
    IHooks hooks,
    UserAdminActions rowActions,
    IServiceProvider services,
    IStringLocalizer translator,
    ILogger<UserListService> logger)
{
    private static readonly HashSet<string> CoreColumnIds = new(StringComparer.Ordinal)
    {
        "username",
        "id",
        "display-name",
        "email",
        "role",
        "registered",
        "last-login",
        "last-login-ip",
    };

    private sealed record AuthorizedColumn(
        string FullId,
        string PluginId,
        string LocalId,
        string Label,
        AdminAlign Align,
        int Order,
        bool DefaultHidden,
        UserNumericOrder? NumberOrder);

    private sealed record AuthorizedColumnSet(
        string PluginId,
        IReadOnlyList<AuthorizedColumn> Columns,
        IReadOnlySet<string> LocalIds,
        UserAdminColumnLoader LoadAsync);

    private sealed record AuthorizedFilterOption(
        string Id,
        string Label,
        int Order,
        UserAdminFilterApply Apply);

    private sealed record AuthorizedFilterGroup(
        string ParamKey,
        string PluginId,
        string GroupId,
        string Label,
        string EmptyLabel,
        int Order,
        IReadOnlyList<AuthorizedFilterOption> Options);

    private sealed record ResolvedOrder(
        UserOrder Order,
        UserNumericOrder? NumberOrder,
        string SortKey,
        bool Descending,
        bool IsValidRequestedOrder);

    /// <summary>组装用户列表页数据；无 <c>users:list</c> 能力时返回 <see langword="null"/>。</summary>
    /// <param name="query">已清除删除专用参数并带上屏幕默认分页大小的查询状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>列表页模型，或无权限时返回 <see langword="null"/>。</returns>
    public async Task<UserListModel?> LoadAsync(ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        if (!owned.Contains(Capabilities.UsersList))
        {
            return null;
        }

        var canCreate = owned.Contains(Capabilities.UsersCreate);
        var canEdit = owned.Contains(Capabilities.UsersEdit);
        var canDelete = owned.Contains(Capabilities.UsersDelete);
        var canPromote = owned.Contains(Capabilities.UsersPromote);
        var canViewLoginIp = owned.Contains(Capabilities.SiteDiagnostics);

        var allRoles = await roles.AllAsync(cancellationToken);
        var listContext = new UserAdminListContext(admin.Principal, owned);

        // 1. 查询前收集当前身份已授权的插件列声明与筛选组声明
        var (columnSets, authorizedColumns) = await LoadColumnDeclarationsAsync(listContext, owned, cancellationToken);
        var filterGroups = await LoadFilterDeclarationsAsync(listContext, owned, cancellationToken);

        // 2. 规范化 URL：移除未知、无权限或重复多值的 uf.* 参数，以及无权限/未知的 order 参数
        var authorizedFilterKeys = filterGroups.ToDictionary(static g => g.ParamKey, StringComparer.Ordinal);
        var orderResolution = ResolveOrder(query.Order, authorizedColumns);
        var normalizedQuery = NormalizeQuery(query, authorizedFilterKeys, orderResolution.IsValidRequestedOrder);

        // 重新用规范化后的查询和顺序构造可排序地址
        var sortKey = orderResolution.SortKey;
        var descending = orderResolution.Descending;
        var columns = BuildColumns(authorizedColumns, normalizedQuery, sortKey, descending, canViewLoginIp);
        var defaultHidden = columns
            .Where(static c => c.DefaultHidden)
            .Select(static c => c.Id)
            .ToHashSet(StringComparer.Ordinal);

        // 3. 构造筛选控件与芯片
        var (controls, activeOptions, chips) = BuildFilterControls(filterGroups, normalizedQuery);
        var allFilterParamKeys = filterGroups.Select(static g => g.ParamKey).ToArray();
        var clearFiltersUrl = allFilterParamKeys.Length == 0 ? normalizedQuery.ToString() : normalizedQuery.Without(allFilterParamKeys);
        var (primaryFilters, overflowFilters) = PartitionFilters(controls);
        var overflowResetKeys = overflowFilters.Select(static c => c.Name).ToArray();
        var overflowResetUrl = overflowResetKeys.Length == 0 ? normalizedQuery.ToString() : normalizedQuery.Without(overflowResetKeys);

        // 4. 解析并执行选中的插件筛选，构造 UserQuery
        var requestedRole = normalizedQuery.Text("role");
        var userQuery = new UserQuery
        {
            Search = normalizedQuery.Search,
            Role = requestedRole,
            Order = orderResolution.Order,
            OrderByNumber = orderResolution.NumberOrder,
        }.Paged(normalizedQuery.Page, normalizedQuery.PageSize);

        string? queryError = null;
        string? clearErrorUrl = null;
        string? clearErrorLabel = null;
        var relationalFilters = new List<UserRelationalFilter>(activeOptions.Count);

        foreach (var (_, option) in activeOptions)
        {
            try
            {
                var filter = await option.Apply(userQuery, services, cancellationToken);
                if (filter is null || filter.UserIdQuery is null)
                {
                    throw new InvalidOperationException($"Filter option '{option.Id}' returned null UserRelationalFilter.");
                }

                relationalFilters.Add(filter);
                userQuery = userQuery with { RelationalFilters = relationalFilters };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "用户列表插件筛选 {OptionId} 生成条件失败。", option.Id);
                queryError = translator["UserList.FilterFailed"].Value;
                clearErrorUrl = clearFiltersUrl;
                clearErrorLabel = translator["ContentList.ClearFilters"].Value;
                break;
            }
        }

        // 5. 执行数据库查询（筛选或排序出错时严禁静默扩大结果集）
        UserPage page;
        if (queryError is not null)
        {
            page = new UserPage([], normalizedQuery.Page, normalizedQuery.PageSize, 0);
        }
        else if (relationalFilters.Count > 0 || userQuery.OrderByNumber is not null)
        {
            try
            {
                page = await users.QueryAsync(userQuery, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "执行用户列表扩展查询失败（筛选数 {FilterCount}，自定义排序 {HasNumberOrder}）。", relationalFilters.Count, userQuery.OrderByNumber is not null);
                page = new UserPage([], normalizedQuery.Page, normalizedQuery.PageSize, 0);
                if (relationalFilters.Count > 0)
                {
                    queryError = translator["UserList.FilterFailed"].Value;
                    clearErrorUrl = clearFiltersUrl;
                    clearErrorLabel = translator["ContentList.ClearFilters"].Value;
                }
                else
                {
                    queryError = translator["UserList.SortFailed"].Value;
                    clearErrorUrl = normalizedQuery.With("order", null);
                    clearErrorLabel = translator["UserList.ClearSort"].Value;
                }
            }
        }
        else
        {
            page = await users.QueryAsync(userQuery, cancellationToken);
        }

        // 6. 单次 GROUP BY 统计角色视图（总人数独立计算；无任何用户筛选且查询正常时直接复用当前页 Total）
        var roleCounts = await users.CountByRoleAsync(allRoles, cancellationToken);
        var hasUserFilter = !string.IsNullOrWhiteSpace(normalizedQuery.Search)
            || requestedRole is not null
            || relationalFilters.Count > 0
            || queryError is not null;
        var totalUsers = hasUserFilter
            ? await users.CountAsync(new UserQuery(), cancellationToken)
            : page.Total;

        var allViewUrl = normalizedQuery.With("role", null);
        var views = new List<NpViewLink>
        {
            new(translator["PatternsPanel.All"].Value, allViewUrl, totalUsers, requestedRole is null),
        };
        foreach (var role in allRoles)
        {
            var count = roleCounts.GetValueOrDefault(role.Id);
            if (count > 0 || string.Equals(role.Name, requestedRole, StringComparison.Ordinal))
            {
                views.Add(new NpViewLink(
                    RoleLabel(allRoles, role.Name),
                    normalizedQuery.With("role", role.Name),
                    count,
                    string.Equals(role.Name, requestedRole, StringComparison.Ordinal)));
            }
        }

        // 7. 当前页非空时批量加载头像、插件计算列单元格及插件行操作
        var visibleUsers = canViewLoginIp
            ? page.Items
            : [.. page.Items.Select(static u => u.LastLoginIp is null ? u : u with { LastLoginIp = null })];
        var avatars = new Dictionary<long, MediaItem>();
        var cellsByColumn = new Dictionary<string, IReadOnlyDictionary<long, UserListCell>>(StringComparer.Ordinal);
        var hasPartialPluginError = false;
        IReadOnlyDictionary<long, IReadOnlyList<ResolvedUserAdminAction>> actionsByUser =
            new Dictionary<long, IReadOnlyList<ResolvedUserAdminAction>>();

        if (visibleUsers.Count > 0)
        {
            var avatarIds = visibleUsers
                .Where(static u => u.AvatarMediaId is not null)
                .Select(static u => u.AvatarMediaId!.Value)
                .Distinct()
                .ToArray();
            if (avatarIds.Length > 0)
            {
                avatars = new Dictionary<long, MediaItem>(await media.ForIdsAsync(avatarIds, cancellationToken));
            }

            var pageUserIds = visibleUsers.Select(static u => u.Id).ToHashSet();
            foreach (var set in columnSets)
            {
                try
                {
                    var loaded = await set.LoadAsync(
                        new UserAdminList(visibleUsers, admin.Principal, set.LocalIds),
                        services,
                        cancellationToken);
                    if (loaded is null)
                    {
                        continue;
                    }

                    foreach (var columnValues in loaded)
                    {
                        if (columnValues is null || !set.LocalIds.Contains(columnValues.Id) || columnValues.Values is null)
                        {
                            continue;
                        }

                        var fullId = $"{set.PluginId}.{columnValues.Id}";
                        var sanitized = new Dictionary<long, UserListCell>(Math.Min(columnValues.Values.Count, pageUserIds.Count));
                        foreach (var (userId, cell) in columnValues.Values)
                        {
                            if (!pageUserIds.Contains(userId) || cell is null)
                            {
                                continue;
                            }

                            var safeUrl = cell.Url is null ? null : AdminPaths.TryAdminLink(cell.Url);
                            sanitized[userId] = new UserListCell(
                                cell.Text ?? "",
                                string.IsNullOrWhiteSpace(cell.Secondary) ? null : cell.Secondary,
                                string.IsNullOrWhiteSpace(cell.Badge) ? null : cell.Badge,
                                MapTone(cell.BadgeTone),
                                safeUrl);
                        }

                        cellsByColumn[fullId] = sanitized;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "加载用户列表插件计算列失败：插件 {PluginId}。", set.PluginId);
                    hasPartialPluginError = true;
                }
            }

            actionsByUser = await rowActions.LoadAsync(visibleUsers, UserAdminSurface.List, owned, cancellationToken);
        }

        var rows = new List<UserListRow>(visibleUsers.Count);
        foreach (var user in visibleUsers)
        {
            var avatarUrl = user.AvatarMediaId is { } avatarId && avatars.TryGetValue(avatarId, out var mediaItem) && mediaItem.IsImage
                ? media.UrlFor(mediaItem, ImageSizes.Thumbnail)
                : null;
            var rowCells = new Dictionary<string, UserListCell>(StringComparer.Ordinal);
            foreach (var col in authorizedColumns)
            {
                if (cellsByColumn.TryGetValue(col.FullId, out var map) && map.TryGetValue(user.Id, out var cell))
                {
                    rowCells[col.FullId] = cell;
                }
            }

            var rowActionsList = actionsByUser.GetValueOrDefault(user.Id) ?? [];
            rows.Add(new UserListRow(user, avatarUrl, rowCells, rowActionsList));
        }

        return new UserListModel
        {
            Query = normalizedQuery,
            Page = page,
            Roles = allRoles,
            Columns = columns,
            DefaultHiddenColumns = defaultHidden,
            Rows = rows,
            Views = views,
            PrimaryFilters = primaryFilters,
            OverflowFilters = overflowFilters,
            OverflowResetUrl = overflowResetUrl,
            Chips = chips,
            ClearFiltersUrl = clearFiltersUrl,
            UsernameSortUrl = SortUrl(normalizedQuery, "username", sortKey, descending, defaultDescending: false),
            UsernameSorted = Sorted("username", sortKey, descending),
            CanCreate = canCreate,
            CanEdit = canEdit,
            CanDelete = canDelete,
            CanPromote = canPromote,
            QueryError = queryError,
            ClearErrorUrl = clearErrorUrl,
            ClearErrorLabel = clearErrorLabel,
            HasPartialPluginError = hasPartialPluginError,
        };
    }

    private async Task<(List<AuthorizedColumnSet> Sets, List<AuthorizedColumn> Columns)> LoadColumnDeclarationsAsync(
        UserAdminListContext context,
        IReadOnlySet<string> capabilities,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<UserAdminColumnSet> raw;
        try
        {
            raw = await hooks.ApplyAsync(UserHooks.AdminColumns, [], context, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "收集用户列表插件计算列声明失败。");
            return ([], []);
        }

        var sets = new List<AuthorizedColumnSet>();
        var columns = new List<AuthorizedColumn>();
        var seenColumnIds = new HashSet<string>(CoreColumnIds, StringComparer.Ordinal);

        foreach (var set in raw)
        {
            if (set is null || set.LoadAsync is null || set.Columns is null || !UserAdminActions.IsAllowedPluginId(set.PluginId))
            {
                continue;
            }

            var setColumns = new List<AuthorizedColumn>();
            var localIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var col in set.Columns)
            {
                if (col is null
                    || !UserAdminActions.IsValidLocalId(col.Id)
                    || string.IsNullOrWhiteSpace(col.Label))
                {
                    continue;
                }

                if (col.Capability is not null && !capabilities.Contains(col.Capability))
                {
                    continue;
                }

                var fullId = $"{set.PluginId}.{col.Id}";
                if (!seenColumnIds.Add(fullId))
                {
                    logger.LogWarning("忽略重复或与核心冲突的用户列表计算列：{ColumnId}。", fullId);
                    continue;
                }

                var label = admin.Localize(set.PluginId, col.Label).Trim();
                if (label.Length == 0)
                {
                    continue;
                }

                var authorized = new AuthorizedColumn(
                    fullId,
                    set.PluginId,
                    col.Id,
                    label,
                    col.Align,
                    col.Order,
                    col.DefaultHidden,
                    col.NumberOrder);
                setColumns.Add(authorized);
                columns.Add(authorized);
                localIds.Add(col.Id);
            }

            if (setColumns.Count > 0)
            {
                sets.Add(new AuthorizedColumnSet(set.PluginId, setColumns, localIds, set.LoadAsync));
            }
        }

        columns.Sort(static (left, right) =>
        {
            var orderComparison = left.Order.CompareTo(right.Order);
            if (orderComparison != 0)
            {
                return orderComparison;
            }

            var pluginComparison = string.CompareOrdinal(left.PluginId, right.PluginId);
            return pluginComparison != 0 ? pluginComparison : string.CompareOrdinal(left.LocalId, right.LocalId);
        });

        return (sets, columns);
    }

    private async Task<List<AuthorizedFilterGroup>> LoadFilterDeclarationsAsync(
        UserAdminListContext context,
        IReadOnlySet<string> capabilities,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<UserAdminFilterGroup> raw;
        try
        {
            raw = await hooks.ApplyAsync(UserHooks.AdminFilters, [], context, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "收集用户列表插件筛选声明失败。");
            return [];
        }

        var groups = new List<AuthorizedFilterGroup>();
        var seenParamKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var group in raw)
        {
            if (group is null
                || group.Options is null
                || !UserAdminActions.IsAllowedPluginId(group.PluginId)
                || !UserAdminActions.IsValidLocalId(group.Id)
                || string.IsNullOrWhiteSpace(group.Label))
            {
                continue;
            }

            if (group.Capability is not null && !capabilities.Contains(group.Capability))
            {
                continue;
            }

            var paramKey = $"uf.{group.PluginId}.{group.Id}";
            if (!seenParamKeys.Add(paramKey))
            {
                logger.LogWarning("忽略重复的用户列表筛选组：{FilterKey}。", paramKey);
                continue;
            }

            var options = new List<AuthorizedFilterOption>();
            var seenOptionIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var option in group.Options)
            {
                if (option is null
                    || option.Apply is null
                    || !UserAdminActions.IsValidLocalId(option.Id)
                    || string.IsNullOrWhiteSpace(option.Label))
                {
                    continue;
                }

                if (option.Capability is not null && !capabilities.Contains(option.Capability))
                {
                    continue;
                }

                if (!seenOptionIds.Add(option.Id))
                {
                    continue;
                }

                var optionLabel = admin.Localize(group.PluginId, option.Label).Trim();
                if (optionLabel.Length > 0)
                {
                    options.Add(new AuthorizedFilterOption(option.Id, optionLabel, option.Order, option.Apply));
                }
            }

            if (options.Count == 0)
            {
                continue;
            }

            options.Sort(static (left, right) =>
            {
                var orderComparison = left.Order.CompareTo(right.Order);
                return orderComparison != 0 ? orderComparison : string.CompareOrdinal(left.Id, right.Id);
            });

            var groupLabel = admin.Localize(group.PluginId, group.Label).Trim();
            if (groupLabel.Length == 0)
            {
                continue;
            }

            var emptyLabel = string.IsNullOrWhiteSpace(group.EmptyLabel)
                ? groupLabel
                : admin.Localize(group.PluginId, group.EmptyLabel).Trim();

            groups.Add(new AuthorizedFilterGroup(paramKey, group.PluginId, group.Id, groupLabel, emptyLabel, group.Order, options));
        }

        groups.Sort(static (left, right) =>
        {
            var orderComparison = left.Order.CompareTo(right.Order);
            if (orderComparison != 0)
            {
                return orderComparison;
            }

            var pluginComparison = string.CompareOrdinal(left.PluginId, right.PluginId);
            return pluginComparison != 0 ? pluginComparison : string.CompareOrdinal(left.GroupId, right.GroupId);
        });

        return groups;
    }

    private static ListQuery NormalizeQuery(
        ListQuery query,
        IReadOnlyDictionary<string, AuthorizedFilterGroup> authorizedFilters,
        bool isValidRequestedOrder)
    {
        var invalidKeys = new List<string>();
        foreach (var key in query.Keys)
        {
            if (key.StartsWith("uf.", StringComparison.Ordinal))
            {
                if (!authorizedFilters.TryGetValue(key, out var group)
                    || query.RawCount(key) > 1
                    || query.Text(key) is not { } selected
                    || !group.Options.Any(o => string.Equals(o.Id, selected, StringComparison.Ordinal)))
                {
                    invalidKeys.Add(key);
                }
            }
        }

        if (!isValidRequestedOrder && query.Order is not null)
        {
            invalidKeys.Add("order");
        }

        if (invalidKeys.Count == 0)
        {
            return query;
        }

        var hadPage = query.Number("page");
        var cleaned = ListQuery.Parse(query.Without(invalidKeys)).WithDefaultPageSize(query.DefaultPageSize);
        if (hadPage is > 1)
        {
            cleaned = ListQuery.Parse(cleaned.With("page", hadPage.Value.ToString(CultureInfo.InvariantCulture), resetPage: false))
                .WithDefaultPageSize(query.DefaultPageSize);
        }

        return cleaned;
    }

    private static ResolvedOrder ResolveOrder(string? raw, IReadOnlyList<AuthorizedColumn> pluginColumns)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return new ResolvedOrder(UserOrder.UserName, null, "username", Descending: false, IsValidRequestedOrder: true);
        }

        var descending = raw.StartsWith('-');
        var key = descending ? raw[1..] : raw;

        if (key.StartsWith("computed:", StringComparison.Ordinal))
        {
            var columnId = key["computed:".Length..];
            var col = pluginColumns.FirstOrDefault(c => string.Equals(c.FullId, columnId, StringComparison.Ordinal));
            if (col?.NumberOrder is { } numberOrder)
            {
                return new ResolvedOrder(
                    UserOrder.UserName,
                    numberOrder with { Descending = descending },
                    key,
                    descending,
                    IsValidRequestedOrder: true);
            }

            return new ResolvedOrder(UserOrder.UserName, null, "username", Descending: false, IsValidRequestedOrder: false);
        }

        return key switch
        {
            "username" => new ResolvedOrder(descending ? UserOrder.UserNameDescending : UserOrder.UserName, null, "username", descending, true),
            "id" => new ResolvedOrder(descending ? UserOrder.IdDescending : UserOrder.IdAscending, null, "id", descending, true),
            "registered" => new ResolvedOrder(descending ? UserOrder.CreatedDescending : UserOrder.CreatedAscending, null, "registered", descending, true),
            "last-login" => new ResolvedOrder(descending ? UserOrder.LastLoginDescending : UserOrder.LastLoginAscending, null, "last-login", descending, true),
            _ => new ResolvedOrder(UserOrder.UserName, null, "username", Descending: false, IsValidRequestedOrder: false),
        };
    }

    private List<UserListColumn> BuildColumns(
        IReadOnlyList<AuthorizedColumn> pluginColumns,
        ListQuery query,
        string sortKey,
        bool descending,
        bool canViewLoginIp)
    {
        var columns = new List<UserListColumn>((canViewLoginIp ? 7 : 6) + pluginColumns.Count)
        {
            new(
                "id",
                translator["UserList.Uid"].Value,
                AdminAlign.Start,
                "id",
                SortUrl(query, "id", sortKey, descending, defaultDescending: false),
                Sorted("id", sortKey, descending),
                UserListColumnKind.Id),
            new(
                "display-name",
                translator["CreatePatternDialog.DisplayName"].Value,
                AdminAlign.Start,
                null,
                null,
                null,
                UserListColumnKind.DisplayName),
            new(
                "email",
                translator["AuditWriter.Email"].Value,
                AdminAlign.Start,
                null,
                null,
                null,
                UserListColumnKind.Email),
            new(
                "role",
                translator["AccountPage.Role"].Value,
                AdminAlign.Start,
                null,
                null,
                null,
                UserListColumnKind.Role),
            new(
                "registered",
                translator["UserList.RegisteredAt"].Value,
                AdminAlign.Start,
                "registered",
                SortUrl(query, "registered", sortKey, descending, defaultDescending: true),
                Sorted("registered", sortKey, descending),
                UserListColumnKind.Registered),
            new(
                "last-login",
                translator["UserList.LastLoginAt"].Value,
                AdminAlign.Start,
                "last-login",
                SortUrl(query, "last-login", sortKey, descending, defaultDescending: true),
                Sorted("last-login", sortKey, descending),
                UserListColumnKind.LastLogin),
        };

        if (canViewLoginIp)
        {
            columns.Add(new(
                "last-login-ip",
                translator["UserList.LastLoginIp"].Value,
                AdminAlign.Start,
                null,
                null,
                null,
                UserListColumnKind.LastLoginIp,
                DefaultHidden: true));
        }

        foreach (var col in pluginColumns)
        {
            var colSortKey = col.NumberOrder is not null ? "computed:" + col.FullId : null;
            var colSortUrl = colSortKey is null
                ? null
                : SortUrl(query, colSortKey, sortKey, descending, col.NumberOrder!.Descending);
            columns.Add(new UserListColumn(
                col.FullId,
                col.Label,
                col.Align,
                colSortKey,
                colSortUrl,
                Sorted(colSortKey, sortKey, descending),
                UserListColumnKind.Plugin,
                col.DefaultHidden,
                col.NumberOrder));
        }

        return columns;
    }

    private static (
        List<UserListFilterControl> Controls,
        List<(AuthorizedFilterGroup Group, AuthorizedFilterOption Option)> ActiveOptions,
        List<UserListChip> Chips) BuildFilterControls(
            IReadOnlyList<AuthorizedFilterGroup> groups,
            ListQuery query)
    {
        var controls = new List<UserListFilterControl>(groups.Count);
        var activeOptions = new List<(AuthorizedFilterGroup, AuthorizedFilterOption)>();
        var chips = new List<UserListChip>();

        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            var selectedId = query.Text(group.ParamKey);
            var selectedOption = selectedId is null
                ? null
                : group.Options.FirstOrDefault(o => string.Equals(o.Id, selectedId, StringComparison.Ordinal));

            if (selectedOption is not null)
            {
                activeOptions.Add((group, selectedOption));
                chips.Add(new UserListChip(group.Label, selectedOption.Label, query.With(group.ParamKey, null)));
            }

            controls.Add(new UserListFilterControl(
                group.ParamKey,
                i == 0 ? "np-user-filter" : FormattableString.Invariant($"np-user-filter-{i}"),
                group.ParamKey,
                group.Label,
                group.Label,
                group.EmptyLabel,
                [.. group.Options.Select(static o => (o.Id, o.Label))],
                selectedOption?.Id));
        }

        return (controls, activeOptions, chips);
    }

    private static (IReadOnlyList<UserListFilterControl> Primary, IReadOnlyList<UserListFilterControl> Overflow) PartitionFilters(
        List<UserListFilterControl> controls)
    {
        const int maxInlineWithoutOverflow = 3;
        const int defaultPrimaryWhenOverflowing = 2;

        if (controls.Count == 0)
        {
            return ([], []);
        }

        if (controls.Count <= maxInlineWithoutOverflow)
        {
            return (controls, []);
        }

        return ([.. controls.Take(defaultPrimaryWhenOverflowing)], [.. controls.Skip(defaultPrimaryWhenOverflowing)]);
    }

    private static string SortUrl(ListQuery query, string key, string currentKey, bool descending, bool defaultDescending)
    {
        var nextDescending = string.Equals(key, currentKey, StringComparison.Ordinal) ? !descending : defaultDescending;
        return query.With("order", (nextDescending ? "-" : "") + key);
    }

    private static string? Sorted(string? key, string currentKey, bool descending) =>
        key is not null && string.Equals(key, currentKey, StringComparison.Ordinal) ? (descending ? "desc" : "asc") : null;

    private string RoleLabel(IReadOnlyList<Role> allRoles, string name) =>
        allRoles.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.Ordinal))?.Label is { Length: > 0 } label
            ? translator[label].Value
            : name;

    private static NpTone MapTone(AdminNoticeTone? tone) => tone switch
    {
        AdminNoticeTone.Info => NpTone.Info,
        AdminNoticeTone.Success => NpTone.Success,
        AdminNoticeTone.Warning => NpTone.Warning,
        AdminNoticeTone.Danger => NpTone.Danger,
        _ => NpTone.Neutral,
    };
}
