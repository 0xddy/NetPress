using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;

namespace NetPress.Admin;

/// <summary>列的对齐。</summary>
public enum AdminAlign
{
    /// <summary>靠左（文字）。</summary>
    Start,

    /// <summary>居中。</summary>
    Center,

    /// <summary>靠右（数字）。</summary>
    End,
}

/// <summary>渲染一个计算列的单元格时的上下文。</summary>
/// <param name="Content">这一行的内容。</param>
/// <param name="Services">请求作用域的服务。</param>
/// <param name="CancellationToken">取消令牌。</param>
public sealed record AdminCellContext(Content Content, IServiceProvider Services, CancellationToken CancellationToken);

/// <summary>列表页上的一列（19「列表页」）：直接显示一个字段，或由委托算出来的文字。</summary>
public sealed record AdminListColumn
{
    /// <summary>列 ID：字段列就是字段名；计算列自取，同一个类型里唯一。</summary>
    public required string Id { get; init; }

    /// <summary>列标题。</summary>
    public required string Label { get; init; }

    /// <summary>直接显示的字段名；计算列为 <see langword="null"/>。</summary>
    public string? Field { get; init; }

    /// <summary>能否按它排序（只有可索引的字段列可以）。</summary>
    public bool Sortable { get; init; }

    /// <summary>对齐。</summary>
    public AdminAlign Align { get; init; }

    /// <summary>缺省隐藏（在列设置里打开）。</summary>
    public bool Hidden { get; init; }

    /// <summary>顺序，越小越靠前；核心列用 10 的倍数，插件列缺省 100 排在后面。</summary>
    public int Order { get; init; } = 100;

    /// <summary>计算列的渲染：返回纯文字（页面会转义）；<see langword="null"/> 显示「—」。</summary>
    public Func<AdminCellContext, ValueTask<string?>>? Render { get; init; }

    /// <summary>可选的站点可用性判断。为假时列表、排序和显示选项均不提供这列。</summary>
    public Func<IServiceProvider, CancellationToken, ValueTask<bool>>? Available { get; init; }

    /// <summary>可选的数据库数字排序。用户由此列的表头选择方向。</summary>
    public ContentNumericOrder? NumberOrder { get; init; }

    /// <summary>登记它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>列表页的一个开关式筛选（「更多筛选」里的一项）：选中后对查询做一次变换。</summary>
public sealed record AdminListFilter
{
    /// <summary>筛选 ID（出现在查询串 <c>filter=</c> 里）。</summary>
    public required string Id { get; init; }

    /// <summary>显示名。</summary>
    public required string Label { get; init; }

    /// <summary>筛选组的显示名。每组渲染一个下拉，未分组项沿用「更多筛选」。</summary>
    public string? Group { get; init; }

    /// <summary>变换查询。</summary>
    public required Func<ContentQuery, IServiceProvider, ContentQuery> Apply { get; init; }

    /// <summary>登记它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>执行批量操作时的上下文：选中的内容 ID、当前用户、请求作用域的服务。处理器自己做对象级授权。</summary>
/// <param name="ContentType">内容类型。</param>
/// <param name="Ids">选中的内容 ID。</param>
/// <param name="User">当前用户。</param>
/// <param name="Services">请求作用域的服务。</param>
/// <param name="CancellationToken">取消令牌。</param>
public sealed record AdminBulkContext(string ContentType, IReadOnlyList<long> Ids, ClaimsPrincipal User, IServiceProvider Services, CancellationToken CancellationToken);

/// <summary>批量操作的结果：成功与失败的条数，可带一句话。</summary>
/// <param name="Succeeded">成功条数。</param>
/// <param name="Failed">失败条数。</param>
/// <param name="Message">给用户的一句话；<see langword="null"/> 用「已处理 n 项」。</param>
public sealed record AdminBulkResult(int Succeeded, int Failed, string? Message = null)
{
    /// <summary>处理结束后可跳转到站内后台页面。宿主校验本地后台路径。</summary>
    public string? RedirectPath { get; init; }
}

/// <summary>列表页的一个批量操作。</summary>
public sealed record AdminBulkAction
{
    /// <summary>操作 ID。</summary>
    public required string Id { get; init; }

    /// <summary>显示名。</summary>
    public required string Label { get; init; }

    /// <summary>处理器：对选中的内容执行，返回成功 / 失败条数。</summary>
    public required Func<AdminBulkContext, Task<AdminBulkResult>> Handler { get; init; }

    /// <summary>可见所需的能力；<see langword="null"/> 为有该类型的编辑能力即可。</summary>
    public string? Capability { get; init; }

    /// <summary>是否危险操作（执行前要确认）。</summary>
    public bool Danger { get; init; }

    /// <summary>登记它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>某个内容类型的列表声明：合并了核心与各插件的登记。</summary>
public sealed record AdminListDefinition(string ContentType)
{
    /// <summary>登记的列（字段列与计算列）。</summary>
    public IReadOnlyList<AdminListColumn> Columns { get; init; } = [];

    /// <summary>登记的筛选。</summary>
    public IReadOnlyList<AdminListFilter> Filters { get; init; } = [];

    /// <summary>登记的批量操作。</summary>
    public IReadOnlyList<AdminBulkAction> BulkActions { get; init; } = [];

    /// <summary>缺省排序的字段与方向；<see langword="null"/> 为核心缺省（发布时间倒序）。</summary>
    public (string Field, bool Descending)? DefaultSort { get; init; }

    /// <summary>被插件隐藏的核心列 ID（作者、分类法、日期……）。</summary>
    public IReadOnlySet<string> HiddenColumns { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>缺省隐藏的列 ID（首次进入列表时不勾选，仍在「显示选项」中可按需打开）。</summary>
    public IReadOnlySet<string> DefaultHiddenColumns { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>优先平铺在工具栏主行的筛选键顺序（分类法名、<c>author</c> 或分组筛选名；最多外露前 3 个，其余自动收纳进「更多筛选」面板）。</summary>
    public IReadOnlyList<string> PrimaryFilters { get; init; } = [];

    /// <summary>在列表筛选 UI 中隐藏的筛选键（分类法名、<c>author</c> 或分组筛选名；不阻断 URL 参数直接筛选）。</summary>
    public IReadOnlySet<string> HiddenFilters { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>流式登记列表声明（19「列表页」）。</summary>
public sealed class AdminListBuilder
{
    private readonly List<AdminListColumn> _columns = [];
    private readonly List<AdminListFilter> _filters = [];
    private readonly List<AdminBulkAction> _bulk = [];
    private readonly HashSet<string> _hidden = new(StringComparer.Ordinal);
    private readonly HashSet<string> _defaultHidden = new(StringComparer.Ordinal);
    private readonly List<string> _primaryFilters = [];
    private readonly HashSet<string> _hiddenFilters = new(StringComparer.Ordinal);
    private (string Field, bool Descending)? _sort;

    /// <summary>创建。</summary>
    /// <param name="contentType">内容类型。</param>
    /// <param name="pluginId">登记方。</param>
    public AdminListBuilder(string contentType, string pluginId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ContentType = contentType;
        PluginId = pluginId;
    }

    /// <summary>内容类型。</summary>
    public string ContentType { get; }

    /// <summary>登记方。</summary>
    public string PluginId { get; }

    /// <summary>加一个字段列：直接显示该字段的值。</summary>
    /// <param name="field">字段名。</param>
    /// <param name="label">列标题；<see langword="null"/> 用字段的显示名。</param>
    /// <param name="sortable">能否排序（字段必须可索引）。</param>
    /// <param name="align">对齐。</param>
    /// <param name="hidden">缺省隐藏。</param>
    /// <param name="order">顺序。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder Column(string field, string? label = null, bool sortable = false, AdminAlign align = AdminAlign.Start, bool hidden = false, int order = 100)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        _columns.Add(new AdminListColumn { Id = field, Label = label ?? field, Field = field, Sortable = sortable, Align = align, Hidden = hidden, Order = order, PluginId = PluginId });
        return this;
    }

    /// <summary>加一个计算列（公开 API 分析器不许带可选参数的重载同名，所以不叫 Column）。</summary>
    /// <param name="id">列 ID。</param>
    /// <param name="label">列标题。</param>
    /// <param name="render">算出单元格文字。</param>
    /// <param name="align">对齐。</param>
    /// <param name="hidden">缺省隐藏。</param>
    /// <param name="order">顺序。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder Computed(string id, string label, Func<AdminCellContext, ValueTask<string?>> render, AdminAlign align = AdminAlign.Start, bool hidden = false, int order = 100)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(render);
        _columns.Add(new AdminListColumn { Id = id, Label = label, Render = render, Align = align, Hidden = hidden, Order = order, PluginId = PluginId });
        return this;
    }

    /// <summary>登记计算列，可按站点设置决定是否提供，并使用已有的关系数据排序。</summary>
    /// <param name="column">列定义，须提供渲染委托。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder AddComputed(AdminListColumn column)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentException.ThrowIfNullOrWhiteSpace(column.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(column.Label);
        if (column.Field is not null || column.Render is null)
            throw new ArgumentException("计算列需要渲染委托，且不能绑定内容字段。", nameof(column));
        _columns.Add(column with { PluginId = PluginId });
        return this;
    }

    /// <summary>加一个计算列，渲染时注入一个服务：<c>.ComputedWith("signups", "报名数", (Content c, ISignupCounter counter) => counter.Count(c.Id))</c>。</summary>
    /// <typeparam name="TService">要注入的服务。</typeparam>
    /// <param name="id">列 ID。</param>
    /// <param name="label">列标题。</param>
    /// <param name="render">算出单元格文字。</param>
    /// <param name="align">对齐。</param>
    /// <param name="hidden">缺省隐藏。</param>
    /// <param name="order">顺序。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder ComputedWith<TService>(string id, string label, Func<Content, TService, ValueTask<string?>> render, AdminAlign align = AdminAlign.Start, bool hidden = false, int order = 100)
        where TService : notnull
    {
        ArgumentNullException.ThrowIfNull(render);
        return Computed(id, label, context => render(context.Content, context.Services.GetRequiredService<TService>()), align, hidden, order);
    }

    /// <summary>加一个开关式筛选。</summary>
    /// <param name="id">筛选 ID。</param>
    /// <param name="label">显示名。</param>
    /// <param name="apply">变换查询。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder Filter(string id, string label, Func<ContentQuery, IServiceProvider, ContentQuery> apply)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(apply);
        _filters.Add(new AdminListFilter { Id = id, Label = label, Apply = apply, PluginId = PluginId });
        return this;
    }

    /// <summary>加一个开关式筛选，变换时注入一个服务：<c>.Filter("upcoming", "未开始", (ContentQuery q, TimeProvider clock) => q.WhereField("starts_at", FieldOp.GreaterOrEqual, clock.GetUtcNow()))</c>。</summary>
    /// <typeparam name="TService">要注入的服务。</typeparam>
    /// <param name="id">筛选 ID。</param>
    /// <param name="label">显示名。</param>
    /// <param name="apply">变换查询。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder Filter<TService>(string id, string label, Func<ContentQuery, TService, ContentQuery> apply)
        where TService : notnull
    {
        ArgumentNullException.ThrowIfNull(apply);
        return Filter(id, label, (query, services) => apply(query, services.GetRequiredService<TService>()));
    }

    /// <summary>登记分组内的一项筛选，不同组的选择可以同时生效。</summary>
    /// <param name="group">组标题。</param>
    /// <param name="id">筛选 ID。</param>
    /// <param name="label">选项显示名。</param>
    /// <param name="apply">变换查询。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder FilterInGroup(string group, string id, string label, Func<ContentQuery, IServiceProvider, ContentQuery> apply)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        Filter(id, label, apply);
        _filters[^1] = _filters[^1] with { Group = group };
        return this;
    }

    /// <summary>加一个批量操作。</summary>
    /// <param name="id">操作 ID。</param>
    /// <param name="label">显示名。</param>
    /// <param name="handler">处理器。</param>
    /// <param name="capability">可见所需的能力；<see langword="null"/> 为有编辑能力即可。</param>
    /// <param name="danger">是否危险操作。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder BulkAction(string id, string label, Func<AdminBulkContext, Task<AdminBulkResult>> handler, string? capability = null, bool danger = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(handler);
        _bulk.Add(new AdminBulkAction { Id = id, Label = label, Handler = handler, Capability = capability, Danger = danger, PluginId = PluginId });
        return this;
    }

    /// <summary>缺省排序。</summary>
    /// <param name="field">字段名（可索引）或核心排序键 <c>published</c> / <c>updated</c> / <c>title</c>。</param>
    /// <param name="descending">是否倒序。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder DefaultSort(string field, bool descending = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        _sort = (field, descending);
        return this;
    }

    /// <summary>隐藏一个核心列（<c>author</c>、分类法名、<c>date</c>）或别的插件的列。</summary>
    /// <param name="id">列 ID。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder HideColumn(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        _hidden.Add(id);
        return this;
    }

    /// <summary>将一个或多个列设为缺省隐藏（首次进入列表时不勾选，仍在「显示选项」中可按需打开）。</summary>
    /// <param name="ids">列 ID（如 <c>author</c>、分类法名、<c>date</c> 或插件列 ID）。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder DefaultHiddenColumn(params IReadOnlyList<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        foreach (var id in ids)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            _defaultHidden.Add(id);
        }

        return this;
    }

    /// <summary>指定优先平铺在列表工具栏主行的筛选（分类法名、<c>author</c> 或 <see cref="FilterInGroup"/> 的组名；其余筛选收纳进「更多筛选」面板）。</summary>
    /// <param name="keys">筛选键。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder PrimaryFilter(params IReadOnlyList<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var key in keys)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            if (!_primaryFilters.Contains(key, StringComparer.Ordinal))
            {
                _primaryFilters.Add(key);
            }
        }

        return this;
    }

    /// <summary>隐藏列表筛选 UI 中的一个或多个筛选（分类法名、<c>author</c> 或 <see cref="FilterInGroup"/> 的组名）。</summary>
    /// <param name="keys">筛选键。</param>
    /// <returns>构建器。</returns>
    public AdminListBuilder HideFilter(params IReadOnlyList<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var key in keys)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            _hiddenFilters.Add(key);
        }

        return this;
    }

    /// <summary>合并到已有声明。</summary>
    /// <param name="existing">已有声明；没有为 <see langword="null"/>。</param>
    /// <returns>合并后的声明。</returns>
    public AdminListDefinition MergeInto(AdminListDefinition? existing)
    {
        var baseline = existing ?? new AdminListDefinition(ContentType);
        var hidden = new HashSet<string>(baseline.HiddenColumns, StringComparer.Ordinal);
        hidden.UnionWith(_hidden);
        var defaultHidden = new HashSet<string>(baseline.DefaultHiddenColumns, StringComparer.Ordinal);
        defaultHidden.UnionWith(_defaultHidden);
        var primaryFilters = new List<string>(baseline.PrimaryFilters);
        foreach (var key in _primaryFilters)
        {
            if (!primaryFilters.Contains(key, StringComparer.Ordinal))
            {
                primaryFilters.Add(key);
            }
        }

        var hiddenFilters = new HashSet<string>(baseline.HiddenFilters, StringComparer.Ordinal);
        hiddenFilters.UnionWith(_hiddenFilters);
        return baseline with
        {
            Columns = [.. baseline.Columns, .. _columns],
            Filters = [.. baseline.Filters, .. _filters],
            BulkActions = [.. baseline.BulkActions, .. _bulk],
            DefaultSort = _sort ?? baseline.DefaultSort,
            HiddenColumns = hidden,
            DefaultHiddenColumns = defaultHidden,
            PrimaryFilters = primaryFilters,
            HiddenFilters = hiddenFilters,
        };
    }
}

/// <summary>
/// 列表声明注册表：插件在 <see cref="Plugin.Configure"/> 里给某个内容类型的列表加列、筛选、批量操作、缺省排序
/// （<c>shell.Admin.Lists.For("event", list => list.Column(…).Filter(…))</c>）；可以多次登记同一个类型，累加。核心列（标题、作者、分类法、日期）不用登记。冻结后只读。
/// </summary>
public interface IAdminListRegistry : IRegistry
{
    /// <summary>全部声明。</summary>
    IReadOnlyList<AdminListDefinition> All { get; }

    /// <summary>某个类型的声明；没有登记过为 <see langword="null"/>。</summary>
    /// <param name="contentType">内容类型。</param>
    /// <returns>声明。</returns>
    AdminListDefinition? Find(string contentType);

    /// <summary>给某个内容类型的列表加声明（累加）。</summary>
    /// <param name="contentType">内容类型。</param>
    /// <param name="configure">声明。</param>
    void For(string contentType, Action<AdminListBuilder> configure);
}
