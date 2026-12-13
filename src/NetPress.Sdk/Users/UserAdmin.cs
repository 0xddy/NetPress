using System.Security.Claims;
using NetPress.Admin;

namespace NetPress.Users;

/// <summary>后台用户列表的请求上下文，供插件在分页查询前声明计算列与筛选组。</summary>
/// <param name="Viewer">当前访问后台的用户。</param>
/// <param name="Capabilities">当前用户拥有的能力集合。</param>
public sealed record UserAdminListContext(ClaimsPrincipal Viewer, IReadOnlySet<string> Capabilities);

/// <summary>后台用户列表当前页数据，供插件列组加载器一次性批量读取关联表。</summary>
/// <param name="Users">当前页用户列表。</param>
/// <param name="Viewer">当前访问后台的用户。</param>
/// <param name="ColumnIds">当前用户有权查看的本插件局部列 ID 集合。</param>
public sealed record UserAdminList(IReadOnlyList<User> Users, ClaimsPrincipal Viewer, IReadOnlySet<string> ColumnIds);

/// <summary>用户列表计算列的单个单元格内容（纯文本与受控徽章/链接，全部由宿主自动 HTML 转义）。</summary>
/// <param name="Text">主显示文本。</param>
public sealed record UserAdminCell(string Text)
{
    /// <summary>可选副文案。</summary>
    public string? Secondary { get; init; }

    /// <summary>可选徽章文字。</summary>
    public string? Badge { get; init; }

    /// <summary>可选徽章色调；为 <see langword="null"/> 时使用中性色调。</summary>
    public AdminNoticeTone? BadgeTone { get; init; }

    /// <summary>可选站内后台链接（宿主校验必须是以 <c>/admin/</c> 开头的安全本地路径）。</summary>
    public string? Url { get; init; }
}

/// <summary>插件在用户列表声明的一列。</summary>
/// <param name="Id">插件内唯一的局部列 ID（小写字母开头，仅含小写字母、数字与连字符）。</param>
/// <param name="Label">列标题（由插件翻译目录本地化）。</param>
public sealed record UserAdminColumn(string Id, string Label)
{
    /// <summary>列对齐方式。</summary>
    public AdminAlign Align { get; init; } = AdminAlign.Start;

    /// <summary>排序权重；越小越靠前，插件列默认 100。</summary>
    public int Order { get; init; } = 100;

    /// <summary>首次进入列表且未保存过显示选项时是否默认隐藏。</summary>
    public bool DefaultHidden { get; init; }

    /// <summary>查看及按此列排序所需的能力；为 <see langword="null"/> 时有 <c>users:list</c> 即可见。</summary>
    public string? Capability { get; init; }

    /// <summary>可选数据库整数排序投影（配合 <see cref="UserQuery.OrderByNumber"/> 实现服务端排序）。</summary>
    public UserNumericOrder? NumberOrder { get; init; }
}

/// <summary>某个局部列在当前页各用户的单元格值映射。</summary>
/// <param name="Id">局部列 ID。</param>
/// <param name="Values">用户 ID 到单元格内容的映射；可省略无值的用户。</param>
public sealed record UserAdminColumnValues(string Id, IReadOnlyDictionary<long, UserAdminCell> Values);

/// <summary>批量加载用户列表当前页计算列数据的委托（每页仅触发一次）。</summary>
/// <param name="list">当前页用户及已授权列上下文。</param>
/// <param name="services">请求作用域的服务提供器。</param>
/// <param name="cancellationToken">取消令牌。</param>
/// <returns>各列的单元格映射集合。</returns>
public delegate ValueTask<IReadOnlyList<UserAdminColumnValues>> UserAdminColumnLoader(
    UserAdminList list,
    IServiceProvider services,
    CancellationToken cancellationToken);

/// <summary>插件注册到用户列表的一组计算列及其共享整页加载委托。</summary>
/// <param name="PluginId">声明此列组的插件 ID。</param>
/// <param name="Columns">本插件声明的计算列列表。</param>
/// <param name="LoadAsync">整页批量加载单元格值的委托。</param>
public sealed record UserAdminColumnSet(
    string PluginId,
    IReadOnlyList<UserAdminColumn> Columns,
    UserAdminColumnLoader LoadAsync);

/// <summary>用户行操作出现的后台表面。</summary>
public enum UserAdminSurface
{
    /// <summary>后台用户列表（<c>/admin/users</c>）。</summary>
    List = 0,

    /// <summary>后台用户编辑页顶栏（<c>/admin/users/{id}</c>）。</summary>
    Edit = 1,
}

/// <summary>查询用户扩展行操作的参数。</summary>
/// <param name="Users">目标用户集合（列表页为当前页用户，编辑页为单用户列表）。</param>
/// <param name="Viewer">当前访问后台的用户。</param>
/// <param name="Surface">当前展示位置。</param>
public sealed record UserAdminRowActionsArgs(
    IReadOnlyList<User> Users,
    ClaimsPrincipal Viewer,
    UserAdminSurface Surface);

/// <summary>插件挂载到用户行操作区或编辑页顶栏的站内链接入口。</summary>
/// <param name="PluginId">声明此操作的插件 ID。</param>
/// <param name="Id">插件内唯一的操作 ID（小写字母开头，仅含小写字母、数字与连字符）。</param>
/// <param name="UserId">目标用户 ID（必须属于本次传入的 <see cref="UserAdminRowActionsArgs.Users"/>）。</param>
/// <param name="Label">显示文案（由插件翻译目录本地化）。</param>
/// <param name="Url">站内后台路径（宿主严格校验以 <c>/admin/</c> 开头）。</param>
public sealed record UserAdminRowAction(
    string PluginId,
    string Id,
    long UserId,
    string Label,
    string Url)
{
    /// <summary>排序权重；越小越靠前，插件操作默认 100。</summary>
    public int Order { get; init; } = 100;

    /// <summary>是否以危险操作样式呈现。</summary>
    public bool Danger { get; init; }

    /// <summary>可选无障碍标签。</summary>
    public string? AriaLabel { get; init; }

    /// <summary>可见所需的能力；为 <see langword="null"/> 时按页面自身能力控制。</summary>
    public string? Capability { get; init; }
}

/// <summary>选中某个用户列表筛选项时生成数据库关系筛选条件的委托。</summary>
/// <param name="query">当前已构造的基础用户查询。</param>
/// <param name="services">请求作用域的服务提供器。</param>
/// <param name="cancellationToken">取消令牌。</param>
/// <returns>要附加到用户查询的关系筛选子查询。</returns>
public delegate ValueTask<UserRelationalFilter> UserAdminFilterApply(
    UserQuery query,
    IServiceProvider services,
    CancellationToken cancellationToken);

/// <summary>插件用户列表筛选组内的一个可选项。</summary>
/// <param name="Id">组内唯一的选项 ID（小写字母开头，仅含小写字母、数字与连字符）。</param>
/// <param name="Label">选项显示文案（由插件翻译目录本地化）。</param>
/// <param name="Apply">选中此项时生成数据库筛选条件的委托。</param>
public sealed record UserAdminFilterOption(
    string Id,
    string Label,
    UserAdminFilterApply Apply)
{
    /// <summary>排序权重；越小越靠前，默认 100。</summary>
    public int Order { get; init; } = 100;

    /// <summary>查看及使用此筛选项所需的能力。</summary>
    public string? Capability { get; init; }
}

/// <summary>插件声明到用户列表工具栏的一组下拉筛选。</summary>
/// <param name="PluginId">声明此筛选组的插件 ID。</param>
/// <param name="Id">插件内唯一的组 ID（小写字母开头，仅含小写字母、数字与连字符）。</param>
/// <param name="Label">分组名称（由插件翻译目录本地化）。</param>
/// <param name="Options">该组下的可选筛选项。</param>
public sealed record UserAdminFilterGroup(
    string PluginId,
    string Id,
    string Label,
    IReadOnlyList<UserAdminFilterOption> Options)
{
    /// <summary>排序权重；越小越靠前，默认 100。</summary>
    public int Order { get; init; } = 100;

    /// <summary>查看及使用此筛选组所需的能力。</summary>
    public string? Capability { get; init; }

    /// <summary>未选择任何项时下拉框首位空选项的文案；为空时使用组标题。</summary>
    public string? EmptyLabel { get; init; }
}
