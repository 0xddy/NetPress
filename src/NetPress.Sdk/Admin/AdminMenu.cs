using System.Security.Claims;
using System.Text.RegularExpressions;
using NetPress.Assets;
using NetPress.Hooks;

namespace NetPress.Admin;

/// <summary>后台侧栏的一个分组（19「后台外壳」）：核心有「内容」「外观与扩展」「管理」三组，插件可以加自己的。</summary>
/// <param name="Id">分组 ID：小写字母开头，只含小写字母、数字、连字符。</param>
/// <param name="Label">显示名。</param>
/// <param name="Order">顺序，越小越靠前。</param>
public sealed record AdminMenuGroup(string Id, string Label, int Order);

/// <summary>核心分组的 ID。</summary>
public static class AdminMenuGroups
{
    /// <summary>内容：每个内容类型、媒体、评论。</summary>
    public const string Content = "content";

    /// <summary>外观与扩展：主题、菜单、插件。</summary>
    public const string Appearance = "appearance";

    /// <summary>管理：用户、设置、工具。</summary>
    public const string Manage = "manage";
}

/// <summary>
/// 后台侧栏的一个菜单项（登记用的声明）。一级项带图标与分组；二级项挂在某个一级项下。
/// 运行期由核心按内容类型、分类法与登记项组装成树，再按能力过滤、经 <see cref="AdminHooks.Menu"/> 让插件改。
/// </summary>
public sealed record AdminMenuItem
{
    /// <summary>ID：小写字母开头，只含小写字母、数字、点、冒号、连字符；全站唯一。核心生成的 ID 见 <see cref="AdminMenuIds"/>。</summary>
    public required string Id { get; init; }

    /// <summary>显示名。</summary>
    public required string Label { get; init; }

    /// <summary>站内路径（<c>/admin/…</c>）。一级项为空时点击进第一个可见的子项。</summary>
    public string? Url { get; init; }

    /// <summary>图标名（规范图标集里的名字，如 <c>calendar</c>）；只有一级项显示。</summary>
    public string? Icon { get; init; }

    /// <summary>一级项所属分组（<see cref="AdminMenuGroups"/> 或插件加的分组）；<see langword="null"/> 放在所有分组之前（仪表盘那一组）。二级项忽略。</summary>
    public string? Group { get; init; }

    /// <summary>同组内的顺序，越小越靠前；核心项用 10 的倍数，插件项缺省 100 排在核心项之后。</summary>
    public int Order { get; init; } = 100;

    /// <summary>可见所需的能力：拥有其中任一即可见；空表示登录即可见。一级项还要求至少有一个可见的子项或自己有地址。</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>登记它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>核心生成的菜单项 ID，插件用它们挂二级项或移除核心项。</summary>
public static class AdminMenuIds
{
    /// <summary>仪表盘。</summary>
    public const string Dashboard = "dashboard";

    /// <summary>媒体库。</summary>
    public const string Media = "media";

    /// <summary>评论（评论模块登记）。</summary>
    public const string Comments = "comments";

    /// <summary>外观。</summary>
    public const string Appearance = "appearance";

    /// <summary>插件。</summary>
    public const string Plugins = "plugins";

    /// <summary>用户。</summary>
    public const string Users = "users";

    /// <summary>设置。模块与插件的设置页挂在它下面。</summary>
    public const string Settings = "settings";

    /// <summary>工具：导入、导出、站点健康和审计日志。</summary>
    public const string Tools = "tools";

    /// <summary>某个声明式设置页的菜单项 ID（挂在「设置」下）。</summary>
    /// <param name="key">设置键。</param>
    /// <returns>菜单项 ID。</returns>
    public static string SettingsPage(string key) => "settings:" + key;

    /// <summary>某个内容类型的一级项：<c>content:{type}</c>。</summary>
    /// <param name="type">内容类型名。</param>
    /// <returns>ID。</returns>
    public static string ContentType(string type) => "content:" + type;

    /// <summary>某个分类法的术语页（挂在内容类型下）：<c>terms:{taxonomy}</c>。</summary>
    /// <param name="taxonomy">分类法名。</param>
    /// <returns>ID。</returns>
    public static string Terms(string taxonomy) => "terms:" + taxonomy;
}

/// <summary>
/// 后台菜单注册表：插件在 <see cref="Plugin.Configure"/> 里登记一级项、二级项、分组，或移除核心项；冻结后只读。
/// 内容类型的菜单项不用登记——有 <c>ShowInAdmin</c> 的类型自动出现（带「全部」「新建」与挂接分类法的术语页）。
/// </summary>
public interface IAdminMenuRegistry : IRegistry
{
    /// <summary>全部分组（含核心三组），按登记顺序。</summary>
    IReadOnlyList<AdminMenuGroup> Groups { get; }

    /// <summary>登记的一级项，按登记顺序。</summary>
    IReadOnlyList<AdminMenuItem> Items { get; }

    /// <summary>登记的二级项：父项 ID → 子项。父项可以是核心生成的（如 <c>content:event</c>），也可以是别的插件登记的。</summary>
    IReadOnlyDictionary<string, IReadOnlyList<AdminMenuItem>> Children { get; }

    /// <summary>被移除的项 ID（诊断页显示「被谁移除」）。</summary>
    IReadOnlyList<string> Removed { get; }

    /// <summary>加一个分组；同 ID 已存在则失败。</summary>
    /// <param name="id">分组 ID。</param>
    /// <param name="label">显示名。</param>
    /// <param name="order">顺序。</param>
    void AddGroup(string id, string label, int order = 100);

    /// <summary>登记一级项；同 ID 已存在则失败。</summary>
    /// <param name="item">菜单项。</param>
    void Add(AdminMenuItem item);

    /// <summary>登记二级项。</summary>
    /// <param name="parentId">父项 ID。</param>
    /// <param name="item">菜单项。</param>
    void AddChild(string parentId, AdminMenuItem item);

    /// <summary>移除一项（登记的或核心生成的），连同它的子项。</summary>
    /// <param name="id">菜单项 ID。</param>
    void Remove(string id);
}

/// <summary><see cref="IAdminMenuRegistry"/> 的便捷写法。</summary>
public static class AdminMenuRegistryExtensions
{
    /// <summary>登记一级项：<c>shell.Admin.Menu.Add("acme-events", "活动日历", "/admin/acme/events", icon: "calendar", group: AdminMenuGroups.Content, capability: "content:event:edit")</c>。</summary>
    /// <param name="registry">注册表。</param>
    /// <param name="id">ID。</param>
    /// <param name="label">显示名。</param>
    /// <param name="url">站内路径；一级项可为空（进第一个子项）。</param>
    /// <param name="icon">图标名。</param>
    /// <param name="group">分组；缺省「管理」。</param>
    /// <param name="order">顺序。</param>
    /// <param name="capability">可见所需的能力（任一）。</param>
    public static void Add(this IAdminMenuRegistry registry, string id, string label, string? url, string? icon = null, string? group = AdminMenuGroups.Manage, int order = 100, params IReadOnlyList<string> capability)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Add(new AdminMenuItem { Id = id, Label = label, Url = url, Icon = icon, Group = group, Order = order, Capabilities = [.. capability] });
    }

    /// <summary>登记二级项：<c>shell.Admin.Menu.AddChild(AdminMenuIds.Settings, "acme-events", "活动", "/admin/settings/acme.events", capability: "site:settings")</c>。</summary>
    /// <param name="registry">注册表。</param>
    /// <param name="parentId">父项 ID。</param>
    /// <param name="id">ID。</param>
    /// <param name="label">显示名。</param>
    /// <param name="url">站内路径。</param>
    /// <param name="order">顺序。</param>
    /// <param name="capability">可见所需的能力（任一）。</param>
    public static void AddChild(this IAdminMenuRegistry registry, string parentId, string id, string label, string url, int order = 100, params IReadOnlyList<string> capability)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.AddChild(parentId, new AdminMenuItem { Id = id, Label = label, Url = url, Order = order, Capabilities = [.. capability] });
    }
}

/// <summary>菜单项 ID 与分组 ID 的规则。</summary>
public static partial class AdminMenuNames
{
    /// <summary>是否合法：小写字母开头，只含小写字母、数字、点、冒号、下划线、连字符，不超过 80 个字符。</summary>
    /// <param name="id">ID。</param>
    /// <returns>合法为 <see langword="true"/>。</returns>
    public static bool IsValid([NotNullWhen(true)] string? id) => id is not null && id.Length <= 80 && Pattern().IsMatch(id);

    [GeneratedRegex("^[a-z][a-z0-9._:-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>角标的色调。</summary>
public enum AdminBadgeTone
{
    /// <summary>中性（可更新数之类）。</summary>
    Info,

    /// <summary>需要处理（待审数之类）。</summary>
    Alert,
}

/// <summary>运行期组装好的一个菜单节点（可改）：<see cref="AdminHooks.Menu"/> 的处理器拿到整棵树，可以增删改、加角标。</summary>
public sealed class AdminMenuEntry
{
    /// <summary>ID。</summary>
    public required string Id { get; set; }

    /// <summary>显示名。</summary>
    public required string Label { get; set; }

    /// <summary>站内路径；一级项为空时点击进第一个可见子项。</summary>
    public string? Url { get; set; }

    /// <summary>图标名。</summary>
    public string? Icon { get; set; }

    /// <summary>分组 ID；<see langword="null"/> 放在分组之前。</summary>
    public string? Group { get; set; }

    /// <summary>顺序。</summary>
    public int Order { get; set; } = 100;

    /// <summary>可见所需的能力（任一）；空为登录即可。</summary>
    public IReadOnlyList<string> Capabilities { get; set; } = [];

    /// <summary>登记它的插件。</summary>
    public string PluginId { get; set; } = "";

    /// <summary>子项。</summary>
    public IList<AdminMenuEntry> Children { get; } = [];

    /// <summary>角标数字；<see langword="null"/> 或 0 不显示。</summary>
    public int? Badge { get; set; }

    /// <summary>角标色调。</summary>
    public AdminBadgeTone BadgeTone { get; set; }

    /// <summary>在整棵树里按 ID 找节点（含子项）。</summary>
    /// <param name="entries">树。</param>
    /// <param name="id">ID。</param>
    /// <returns>节点；没有为 <see langword="null"/>。</returns>
    public static AdminMenuEntry? Find(IEnumerable<AdminMenuEntry> entries, string id)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var entry in entries)
        {
            if (entry.Id == id)
            {
                return entry;
            }

            if (Find(entry.Children, id) is { } child)
            {
                return child;
            }
        }

        return null;
    }
}

/// <summary><see cref="AdminHooks.Menu"/> 与 <see cref="AdminHooks.Notices"/> 的参数：当前用户与可用能力。</summary>
/// <param name="User">当前用户。</param>
/// <param name="Capabilities">当前用户拥有的全部能力（已过 <c>Auth.UserCapabilities</c>）。</param>
public sealed record AdminMenuArgs(ClaimsPrincipal User, IReadOnlySet<string> Capabilities);

/// <summary>站点级通知的色调。</summary>
public enum AdminNoticeTone
{
    /// <summary>信息。</summary>
    Info,

    /// <summary>成功。</summary>
    Success,

    /// <summary>警告。</summary>
    Warning,

    /// <summary>危险。</summary>
    Danger,
}

/// <summary>站点级通知里的一个操作按钮。</summary>
/// <param name="Label">按钮文字。</param>
/// <param name="Url">站内路径。</param>
public sealed record AdminNoticeAction(string Label, string Url);

/// <summary>
/// 一条站点级通知（后台每页页头之上的横幅堆叠）：安全模式、被熔断的插件、不可变部署这些持久的不能关；可用更新、建议重启这些可以关（关掉记在浏览器）。
/// 多条按危险 → 警告 → 信息排，超过 3 条折叠。
/// </summary>
/// <param name="Id">ID（关闭状态按它记）。</param>
/// <param name="Tone">色调。</param>
/// <param name="Title">一句话。</param>
/// <param name="Body">原因或影响，最多一句；没有为 <see langword="null"/>。</param>
/// <param name="Dismissible">能否关闭。</param>
/// <param name="Actions">操作按钮（1–2 个）。</param>
public sealed record AdminNotice(string Id, AdminNoticeTone Tone, string Title, string? Body = null, bool Dismissible = false, IReadOnlyList<AdminNoticeAction>? Actions = null);

/// <summary>后台外壳附加的全局静态资源（样式表、经典脚本或 ES 模块），按当前已登录用户能力筛选后由后台根文档输出并自动附带 CSP <c>nonce</c>。</summary>
public sealed record AdminAsset
{
    /// <summary>资源类型（样式表、经典脚本或 ES 模块）。</summary>
    public required AssetKind Kind { get; init; }

    /// <summary>
    /// 资源地址。可写以 <c>/</c> 开头的同源站内路径，或相对插件 <c>wwwroot</c> 的路径（需提供 <see cref="PluginId"/>）；
    /// 后台会拦截外链协议与路径穿越。
    /// </summary>
    public required string Source { get; init; }

    /// <summary>登记它的插件 ID（使用相对 <c>wwwroot</c> 路径时必填；同源站内路径可选）。</summary>
    public string PluginId { get; init; } = "";

    /// <summary>可选 <c>data-*</c> 属性（仅接受合法的 <c>data-[a-z0-9-]+</c> 名称，忽略非法键）。</summary>
    public IReadOnlyDictionary<string, string>? DataAttributes { get; init; }
}

/// <summary>后台钩子。</summary>
public static class AdminHooks
{
    /// <summary>后台管理栏的站内快捷链接。服务端渲染时依处理器顺序追加，按当前能力筛选；支持指向与当前请求有关的页面。</summary>
    public static readonly FilterHook<IReadOnlyList<AdminMenuItem>, AdminMenuArgs> Toolbar = new("admin.toolbar");

    /// <summary>侧栏菜单组装之后、按能力过滤之前：增删改节点、加角标（评论模块用它挂待审数）。处理器拿到的是可改的树。相当于 WordPress 的 <c>admin_menu</c>。</summary>
    public static readonly AsyncFilterHook<IList<AdminMenuEntry>, AdminMenuArgs> Menu = new("admin.menu");

    /// <summary>站点级通知：核心先放入安全模式、熔断、可用更新等，插件追加自己的（如「需要配置 API 密钥」）。相当于 WordPress 的 <c>admin_notices</c>。</summary>
    public static readonly AsyncFilterHook<IList<AdminNotice>, AdminMenuArgs> Notices = new("admin.notices");

    /// <summary>后台外壳附加的全局资源（样式表、经典脚本或 ES 模块）。仅对已登录后台请求触发，按用户能力筛选并自动附带 CSP <c>nonce</c>。</summary>
    public static readonly AsyncFilterHook<IList<AdminAsset>, AdminMenuArgs> Assets = new("admin.assets");
}
