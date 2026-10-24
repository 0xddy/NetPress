namespace NetPress.Admin;

/// <summary>命令面板（Ctrl+K）里的一条命令：跳转到某个页面。按能力过滤；关键词用于搜索匹配。</summary>
public sealed record AdminCommand
{
    /// <summary>ID，规则同菜单项 ID。</summary>
    public required string Id { get; init; }

    /// <summary>显示名，如「新建文章」。</summary>
    public required string Label { get; init; }

    /// <summary>执行后跳转的站内路径。</summary>
    public required string Url { get; init; }

    /// <summary>图标名。</summary>
    public string? Icon { get; init; }

    /// <summary>分组标题（命令面板里按它分组），如「新建」「跳转」；缺省「命令」。</summary>
    public string? Group { get; init; }

    /// <summary>额外的搜索关键词（拼音、别名）。</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>可见所需的能力（任一）；空为登录即可。</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>登记它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>命令面板注册表：插件在 <see cref="Plugin.Configure"/> 里登记命令；冻结后只读。菜单项与内容类型的「新建」命令由核心自动生成，不用登记。</summary>
public interface IAdminCommandRegistry : IRegistry
{
    /// <summary>全部登记的命令。</summary>
    IReadOnlyList<AdminCommand> All { get; }

    /// <summary>登记一条；同 ID 已存在则失败。</summary>
    /// <param name="command">命令。</param>
    void Add(AdminCommand command);

    /// <summary>移除一条（登记的或核心生成的）。</summary>
    /// <param name="id">ID。</param>
    void Remove(string id);
}

/// <summary><see cref="IAdminCommandRegistry"/> 的便捷写法。</summary>
public static class AdminCommandRegistryExtensions
{
    /// <summary>登记一条跳转命令：<c>shell.Admin.Commands.Add("acme-export", "导出活动日历", "/admin/acme/export", capability: "content:event:edit")</c>。</summary>
    /// <param name="registry">注册表。</param>
    /// <param name="id">ID。</param>
    /// <param name="label">显示名。</param>
    /// <param name="url">站内路径。</param>
    /// <param name="icon">图标名。</param>
    /// <param name="group">分组标题。</param>
    /// <param name="capability">可见所需的能力（任一）。</param>
    public static void Add(this IAdminCommandRegistry registry, string id, string label, string url, string? icon = null, string? group = null, params IReadOnlyList<string> capability)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Add(new AdminCommand { Id = id, Label = label, Url = url, Icon = icon, Group = group, Capabilities = [.. capability] });
    }
}

/// <summary>后台注册表的入口：<c>shell.Admin.Menu</c>、<c>shell.Admin.Commands</c>（19「后台外壳」）。</summary>
public interface IAdminBuilder
{
    /// <summary>侧栏菜单。</summary>
    IAdminMenuRegistry Menu { get; }

    /// <summary>命令面板。</summary>
    IAdminCommandRegistry Commands { get; }

    /// <summary>列表声明：给某个内容类型的列表加列、筛选、批量操作、缺省排序。</summary>
    IAdminListRegistry Lists { get; }

    /// <summary>字段编辑器：字段类型 → 后台表单里的编辑组件与读表单方法（内容字段、术语字段、设置页共用）。</summary>
    IAdminFieldEditorRegistry FieldEditors { get; }

    /// <summary>设置页：声明一个按字段渲染的设置页（<c>/admin/settings/{key}</c>，值存通用设置存储）。</summary>
    IAdminSettingsRegistry Settings { get; }

    /// <summary>JS 应用页：后台只渲染外壳与挂载点，页面本体是插件 <c>wwwroot</c> 里的 ES 模块（<see cref="AdminModulePage"/>）。</summary>
    IAdminPageRegistry Pages { get; }
}
