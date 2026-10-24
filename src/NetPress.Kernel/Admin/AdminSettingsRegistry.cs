using System.Text.RegularExpressions;
using NetPress.Admin;
using NetPress.Kernel.Shells;

namespace NetPress.Kernel.Admin;

/// <summary>核心的设置页注册表，每个 Shell 一份：设置键 → 声明；同一个键登记两次报错。冻结后只读。</summary>
public sealed partial class AdminSettingsRegistry : IAdminSettingsRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly Dictionary<string, AdminSettingsPage> _pages = new(StringComparer.Ordinal);
    private readonly List<AdminSettingsPage> _ordered = [];

    /// <inheritdoc />
    public string Name => "admin-settings";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<AdminSettingsPage> All => _ordered;

    /// <inheritdoc />
    public AdminSettingsPage? Find(string key) => key is not null && _pages.TryGetValue(key, out var page) ? page : null;

    /// <inheritdoc />
    public void Add(string key, Action<AdminSettingsBuilder> configure) => Add(RegistrySet.CorePluginId, key, configure);

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void Add(string pluginId, string key, Action<AdminSettingsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        if (IsFrozen)
        {
            throw new InvalidOperationException("设置页注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记");
        }

        if (key is null || !KeyPattern().IsMatch(key))
        {
            throw new ArgumentException($"设置键「{key}」不合法：小写字母开头，只能含字母、数字、点、连字符、下划线", nameof(key));
        }

        if (_pages.TryGetValue(key, out var existing))
        {
            throw new InvalidOperationException($"设置页「{key}」已由 {existing.PluginId} 登记");
        }

        var builder = new AdminSettingsBuilder(key, pluginId);
        configure(builder);
        var page = builder.Build();
        var duplicate = page.Fields.GroupBy(static f => f.Name, StringComparer.Ordinal).FirstOrDefault(static g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"设置页「{key}」的字段「{duplicate.Key}」声明了两次");
        }

        _pages[key] = page;
        var index = _ordered.FindIndex(p => p.Order > page.Order);
        _ordered.Insert(index < 0 ? _ordered.Count : index, page);
    }

    [GeneratedRegex("^[a-z][a-z0-9._-]*$")]
    private static partial Regex KeyPattern();

    private sealed class PluginView(AdminSettingsRegistry core, string pluginId) : IAdminSettingsRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<AdminSettingsPage> All => core.All;

        public AdminSettingsPage? Find(string key) => core.Find(key);

        public void Add(string key, Action<AdminSettingsBuilder> configure) => core.Add(pluginId, key, configure);
    }
}
