namespace NetPress.Admin;

/// <summary>后台「设置」中的一组相关模块页。各插件用同一组地址登记自己的页面。</summary>
/// <param name="url">分组入口，例如 <c>/admin/cache-connections</c>。</param>
/// <param name="title">侧栏及页头使用的翻译键。</param>
/// <param name="textDomain">标题所属的翻译域。</param>
public sealed class AdminSettingsGroup(string url, string title, string textDomain = "netpress")
{
    /// <summary>分组入口。</summary>
    public string Url { get; } = url;

    /// <summary>分组标题。</summary>
    public string Title { get; } = title;

    /// <summary>标题所属的翻译域。</summary>
    public string TextDomain { get; } = textDomain;
}

/// <summary>后台与插件共享的设置页分组。</summary>
public static class AdminSettingsGroups
{
    /// <summary>供缓存适配器登记连接设置的分组。</summary>
    public static AdminSettingsGroup CacheConnections { get; } = new("/admin/cache-connections", Localization.I18n.Mark("AdminSettings.CacheConnections"));

    /// <summary>供内置全文索引与外部搜索引擎适配器登记设置的分组。</summary>
    public static AdminSettingsGroup SearchEngines { get; } = new("/admin/search-engines", Localization.I18n.Mark("AdminSettings.SearchEngines"));
}

/// <summary>
/// 后台的 JS 应用页（后台页面三档里的第三档，见 19）：后台只渲染外壳、标题与一个挂载点，页面本体是一个 ES 模块。
/// 模块默认导出 <c>mount(el, ctx)</c>，返回 <c>unmount()</c>；<c>ctx</c> 带 <c>apiBase</c>、<c>csrf { header, token }</c>、
/// <c>user { id, name, capabilities }</c>、<c>locale</c>、<c>page { url, title, pluginId }</c>。共享依赖（<c>react</c> 等）由后台的 import map 提供，
/// 模块里直接 <c>import</c> 说明符即可，不要打包副本。这类页面不走增强导航。
/// </summary>
public sealed record AdminModulePage
{
    /// <summary>页面地址：必须在 <c>/admin/</c> 下，小写字母、数字、斜杠、连字符、下划线；全站唯一，不能与核心页面重合。</summary>
    public required string Url { get; init; }

    /// <summary>页面标题（顶栏与 <c>&lt;title&gt;</c>）。</summary>
    public required string Title { get; init; }

    /// <summary>
    /// 模块地址。插件写相对自己 <c>wwwroot</c> 的路径（如 <c>admin/calendar.js</c>），运行期映射到 <c>/_plugins/{id}/{version}/…</c>；
    /// 核心写以 <c>/</c> 开头的绝对地址。
    /// </summary>
    public required string Module { get; init; }

    /// <summary>可选样式表，地址规则同 <see cref="Module"/>。</summary>
    public string? Style { get; init; }

    /// <summary>打开所需的能力：拥有其中任一即可；空表示登录即可。</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>作为插件列表的「设置」快捷入口；优先使用首个有访问权限的标记页，未指定时沿用声明式设置表单。仅在插件启用时显示。</summary>
    public bool IsPluginSettings { get; init; }

    /// <summary>所属的设置分组。页面地址应位于组地址下；各成员独立授权和加载。</summary>
    public AdminSettingsGroup? SettingsGroup { get; init; }

    /// <summary>仍可访问此模块的旧地址。菜单与插件设置链接始终使用 <see cref="Url"/>。</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>登记它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>JS 应用页注册表：插件在 <c>Configure</c> 里登记；同一个地址只能登记一次。冻结后只读。</summary>
public interface IAdminPageRegistry : IRegistry
{
    /// <summary>全部 JS 应用页（按登记顺序）。</summary>
    IReadOnlyList<AdminModulePage> All { get; }

    /// <summary>按地址查找（不区分大小写、忽略末尾斜杠）；没有为 <see langword="null"/>。</summary>
    /// <param name="url">页面地址。</param>
    /// <returns>页面。</returns>
    AdminModulePage? Find(string url);

    /// <summary>登记一个 JS 应用页。</summary>
    /// <param name="page">页面。</param>
    void Module(AdminModulePage page);
}

/// <summary><see cref="IAdminPageRegistry"/> 的便捷写法。</summary>
public static class AdminPageRegistryExtensions
{
    /// <summary>登记一个 JS 应用页。</summary>
    /// <param name="registry">注册表。</param>
    /// <param name="url">页面地址（<c>/admin/…</c>）。</param>
    /// <param name="title">标题。</param>
    /// <param name="module">模块地址（插件相对 <c>wwwroot</c>，核心绝对地址）。</param>
    /// <param name="style">可选样式表。</param>
    /// <param name="capability">打开所需的能力（任一即可）。</param>
    public static void Module(this IAdminPageRegistry registry, string url, string title, string module, string? style = null, params IReadOnlyList<string> capability)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Module(new AdminModulePage { Url = url, Title = title, Module = module, Style = style, Capabilities = capability });
    }
}
