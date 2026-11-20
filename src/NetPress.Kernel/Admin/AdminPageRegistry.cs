using System.Text.RegularExpressions;
using NetPress.Admin;
using NetPress.Kernel.Shells;

namespace NetPress.Kernel.Admin;

/// <summary>核心的 JS 应用页注册表，每个 Shell 一份：地址 → 页面；同一个地址登记两次报错。冻结后只读。</summary>
public sealed partial class AdminPageRegistry : IAdminPageRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly Dictionary<string, AdminModulePage> _pages = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AdminModulePage> _ordered = [];

    /// <inheritdoc />
    public string Name => "admin-pages";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<AdminModulePage> All => _ordered;

    /// <inheritdoc />
    public AdminModulePage? Find(string url) => url is not null && _pages.TryGetValue(Normalize(url), out var page) ? page : null;

    /// <inheritdoc />
    public void Module(AdminModulePage page) => Add(RegistrySet.CorePluginId, page);

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private static string Normalize(string url) => url.Length > 1 && url.EndsWith('/') ? url[..^1] : url;

    private void Add(string pluginId, AdminModulePage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (IsFrozen)
        {
            throw new InvalidOperationException("JS 应用页注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记");
        }

        var url = Normalize(page.Url ?? "");
        if (!UrlPattern().IsMatch(url))
        {
            throw new ArgumentException($"JS 应用页地址「{page.Url}」不合法：必须在 /admin/ 下，只能含小写字母、数字、斜杠、连字符、下划线", nameof(page));
        }

        if (string.IsNullOrWhiteSpace(page.Module))
        {
            throw new ArgumentException($"JS 应用页「{page.Url}」没有模块地址", nameof(page));
        }

        if (string.IsNullOrWhiteSpace(page.Title))
        {
            throw new ArgumentException($"JS 应用页「{page.Url}」没有标题", nameof(page));
        }

        if (page.SettingsGroup is { } group &&
            (!UrlPattern().IsMatch(group.Url) || !url.StartsWith(group.Url + "/", StringComparison.Ordinal) ||
             string.IsNullOrWhiteSpace(group.Title) || string.IsNullOrWhiteSpace(group.TextDomain)))
        {
            throw new ArgumentException($"设置页「{url}」必须属于有效的具名分组", nameof(page));
        }

        if (page.SettingsGroup is { } settings && _pages.ContainsKey(settings.Url))
        {
            throw new InvalidOperationException($"设置分组「{settings.Url}」已用作页面地址");
        }

        var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { url };
        foreach (var alias in page.Aliases.Select(Normalize))
        {
            if (!UrlPattern().IsMatch(alias) || !addresses.Add(alias))
            {
                throw new ArgumentException($"页面「{url}」的别名「{alias}」无效或重复", nameof(page));
            }
        }

        foreach (var address in addresses)
        {
            if (_pages.TryGetValue(address, out var existing))
            {
                throw new InvalidOperationException($"JS 应用页「{address}」已由 {existing.PluginId} 登记");
            }

            if (page.SettingsGroup?.Url == address || _ordered.Any(p => p.SettingsGroup?.Url == address))
            {
                throw new InvalidOperationException($"地址「{address}」已用作设置分组");
            }
        }

        var stored = page with { Url = url, PluginId = pluginId };
        foreach (var address in addresses)
        {
            _pages.Add(address, stored);
        }

        _ordered.Add(stored);
    }

    [GeneratedRegex("^/admin/[a-z0-9][a-z0-9/_-]*$")]
    private static partial Regex UrlPattern();

    private sealed class PluginView(AdminPageRegistry core, string pluginId) : IAdminPageRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<AdminModulePage> All => core.All;

        public AdminModulePage? Find(string url) => core.Find(url);

        public void Module(AdminModulePage page) => core.Add(pluginId, page);
    }
}
