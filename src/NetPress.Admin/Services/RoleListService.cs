using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Kernel.Shells;
using NetPress.UI;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>能力矩阵里的一项。</summary>
/// <param name="Name">能力名。</param>
/// <param name="Description">说明（注册表给的一句话）。</param>
/// <param name="Granted">当前角色有没有。</param>
/// <param name="Locked">不能改（管理员角色的 <c>site:*</c> 与 <c>users:promote</c>）。</param>
public sealed record RoleCapabilityItem(string Name, string Description, bool Granted, bool Locked);

/// <summary>能力矩阵的一节。</summary>
/// <param name="Id">分节标识。</param>
/// <param name="Label">分节名。</param>
/// <param name="Prefix">这一节能力名的共同前缀，如 <c>content:post:*</c>。</param>
/// <param name="Source">来源标注（插件登记的才有）。</param>
/// <param name="Stale">来源已停用：这一节的能力不再生效，只显示不可改。</param>
/// <param name="Items">这一节的能力。</param>
public sealed record RoleCapabilityGroup(
    string Id,
    string Label,
    string? Prefix,
    string? Source,
    bool Stale,
    IReadOnlyList<RoleCapabilityItem> Items)
{
    /// <summary>这一节里已授予的项数。</summary>
    public int GrantedCount => Items.Count(static i => i.Granted);
}

/// <summary>左栏角色列表的一行。</summary>
/// <param name="Role">角色。</param>
/// <param name="UserCount">在这个角色里的用户数。</param>
/// <param name="Url">选中它的地址。</param>
public sealed record RoleListRow(Role Role, int UserCount, string Url);

/// <summary>角色与能力页（35 P14）的数据。</summary>
public sealed record RoleListModel
{
    /// <summary>当前地址状态。</summary>
    public required ListQuery Query { get; init; }

    /// <summary>左栏的角色。</summary>
    public required IReadOnlyList<RoleListRow> Rows { get; init; }

    /// <summary>选中的角色。</summary>
    public required Role Selected { get; init; }

    /// <summary>选中角色里的用户数。</summary>
    public required int SelectedUserCount { get; init; }

    /// <summary>右栏的能力矩阵。</summary>
    public required IReadOnlyList<RoleCapabilityGroup> Groups { get; init; }

    /// <summary>「新建」对话框是否打开。</summary>
    public bool Creating { get; init; }

    /// <summary>「复制」对话框要复制的角色。</summary>
    public Role? Copying { get; init; }

    /// <summary>「删除」对话框要删的角色。</summary>
    public Role? Deleting { get; init; }

    /// <summary>要删的角色里的用户数。</summary>
    public int DeletingUserCount { get; init; }

    /// <summary>删除时把用户转到哪个角色的候选。</summary>
    public IReadOnlyList<NpOption> DeleteTargets { get; init; } = [];

    /// <summary>关掉对话框回到的地址。</summary>
    public required string CloseUrl { get; init; }

    /// <summary>选中角色已授予的、注册表里还有的能力数。</summary>
    public int GrantedCount => Groups.Where(static g => !g.Stale).Sum(static g => g.GrantedCount);

    /// <summary>注册表里的能力总数。</summary>
    public int TotalCount => Groups.Where(static g => !g.Stale).Sum(static g => g.Items.Count);
}

/// <summary>
/// 组装角色与能力页（35 P14）：左栏角色与用户数，右栏按内容类型、分类法、媒体与评论、用户、站点、插件分节的能力矩阵。
/// 管理员角色的 <c>site:*</c> 与 <c>users:promote</c> 标为不可改（去掉就再也进不来改回去）；停用插件留下的能力单独一节，只显示不可改。请求作用域。
/// </summary>
public sealed class RoleListService(IRoleDirectory roles, IUserDirectory users, ICapabilityRegistry capabilities, IContentTypeRegistry types, IStringLocalizer translator, IStringLocalizerFactory localizers)
{
    /// <summary>管理员角色里不能去掉的能力。</summary>
    public static IReadOnlyList<string> AdministratorLocks { get; } =
    [
        Capabilities.SiteSettings,
        Capabilities.SiteThemes,
        Capabilities.SitePlugins,
        Capabilities.SiteDiagnostics,
        Capabilities.SiteJobs,
        Capabilities.UsersPromote,
    ];

    /// <summary>某个角色里某项能力能不能改。</summary>
    /// <param name="role">角色名。</param>
    /// <param name="capability">能力名。</param>
    /// <returns>不能改为 <see langword="true"/>。</returns>
    public static bool IsLocked(string role, string capability) =>
        role == CoreRoles.Administrator && AdministratorLocks.Contains(capability, StringComparer.Ordinal);

    /// <summary>组装。</summary>
    /// <param name="query">地址状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public async Task<RoleListModel> LoadAsync(ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var all = await roles.AllAsync(cancellationToken);
        // 对话框的开关只在地址里，不该跟着选角色与提交后的回跳一起带走
        var clean = ListQuery.Parse(query.Without(["new", "copy", "delete"]));
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var rows = new List<RoleListRow>(all.Count);
        foreach (var role in all)
        {
            var count = (await users.QueryAsync(new UserQuery { Role = role.Name, Page = 1, PageSize = 1 }, cancellationToken)).Total;
            counts[role.Name] = count;
            rows.Add(new RoleListRow(role, count, clean.With("role", role.Name)));
        }

        var selected = all.FirstOrDefault(r => r.Name == query.Text("role")) ?? all[0];
        var copying = query.Text("copy") is { } copy ? all.FirstOrDefault(r => r.Name == copy) : null;
        var deleting = query.Text("delete") is { } remove ? all.FirstOrDefault(r => r.Name == remove && !r.IsCore) : null;
        return new RoleListModel
        {
            Query = clean,
            Rows = rows,
            Selected = selected,
            SelectedUserCount = counts[selected.Name],
            Groups = Groups(selected),
            Creating = query.Text("new") == "1",
            Copying = copying,
            Deleting = deleting,
            DeletingUserCount = deleting is null ? 0 : counts[deleting.Name],
            DeleteTargets = deleting is null ? [] : [.. all.Where(r => r.Name != deleting.Name).Select(r => new NpOption(r.Name, CoreRoleLabels.Translate(translator, r.Label)))],
            CloseUrl = clean.ToString(),
        };
    }

    private List<RoleCapabilityGroup> Groups(Role role)
    {
        var granted = new HashSet<string>(role.Capabilities, StringComparer.Ordinal);
        var groups = new List<RoleCapabilityGroup>();
        var taken = new HashSet<string>(StringComparer.Ordinal);

        // 内容类型：一个能力组一节（共用能力组的类型合在一起）
        foreach (var type in types.All)
        {
            var id = "content:" + type.EffectiveCapabilityType;
            if (!groups.Exists(g => g.Id == id))
            {
                Add(groups, id, type.Label.Length > 0 ? localizers.Create(type.PluginId, string.Empty)[type.Label].Value : type.EffectiveCapabilityType, $"content:{type.EffectiveCapabilityType}:*", Items(capabilities.ForContentType(type.Name), role, granted, taken));
            }
        }

        Add(groups, "taxonomy", translator["RoleList.CategoriesAndTags"].Value, "terms:*", Items(Named(taken, static n => n.StartsWith("terms:", StringComparison.Ordinal)), role, granted, taken));
        Add(groups, "content-safety", translator["RoleList.MediaCommentsAndContentSecurity"].Value, null, Items([Capabilities.MediaUpload, Capabilities.CommentsModerate, Capabilities.HtmlUnfiltered], role, granted, taken));
        Add(groups, "users", translator["PatternsPanel.User"].Value, "users:*", Items(Named(taken, static n => n.StartsWith("users:", StringComparison.Ordinal)), role, granted, taken));
        Add(groups, "site", translator["AccountPage.Site"].Value, "site:*", Items(Named(taken, static n => n.StartsWith("site:", StringComparison.Ordinal)), role, granted, taken));

        // 剩下的按登记它的插件分节
        foreach (var byPlugin in capabilities.All.Where(d => !taken.Contains(d.Name)).GroupBy(static d => d.PluginId, StringComparer.Ordinal))
        {
            var core = byPlugin.Key.Length == 0 || byPlugin.Key == RegistrySet.CorePluginId;
            Add(groups, core ? "other" : "plugin:" + byPlugin.Key, core ? translator["RoleList.Other"].Value : byPlugin.Key, null, Items([.. byPlugin.Select(static d => d.Name)], role, granted, taken), core ? null : byPlugin.Key);
        }

        // 停用的插件留下的：不再生效，也不会被保存改掉
        string[] stale = [.. role.Capabilities.Where(c => !capabilities.Contains(c)).Order(StringComparer.Ordinal)];
        if (stale.Length > 0)
        {
            groups.Add(new RoleCapabilityGroup("stale", translator["RoleList.SourceDeactivated"].Value, null, null, true, [.. stale.Select(static c => new RoleCapabilityItem(c, "", true, true))]));
        }

        return groups;
    }

    private void Add(List<RoleCapabilityGroup> groups, string id, string label, string? prefix, List<RoleCapabilityItem> items, string? source = null)
    {
        if (items.Count > 0)
        {
            groups.Add(new RoleCapabilityGroup(id, label, prefix, source ?? Source(items[0].Name), false, items));
        }
    }

    private string? Source(string capability) =>
        capabilities.Find(capability) is { PluginId: { Length: > 0 } plugin } && plugin != RegistrySet.CorePluginId ? plugin : null;

    private IReadOnlyList<string> Named(HashSet<string> taken, Func<string, bool> match) =>
        [.. capabilities.All.Where(d => match(d.Name) && !taken.Contains(d.Name)).Select(static d => d.Name)];

    private List<RoleCapabilityItem> Items(IReadOnlyList<string> names, Role role, HashSet<string> granted, HashSet<string> taken)
    {
        var items = new List<RoleCapabilityItem>(names.Count);
        foreach (var name in names)
        {
            if (capabilities.Contains(name) && taken.Add(name))
            {
                var locked = IsLocked(role.Name, name);
                items.Add(new RoleCapabilityItem(name, AdminContext.DescribeCapability(capabilities, localizers, name, translator), granted.Contains(name) || locked, locked));
            }
        }

        return items;
    }
}
