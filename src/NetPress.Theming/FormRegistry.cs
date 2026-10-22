using System.Text.RegularExpressions;
using NetPress.Kernel.Shells;
using NetPress.Themes;

namespace NetPress.Theming;

/// <summary>核心的前台表单注册表，每个 Shell 一份：核心表单先登记，插件在 <c>Configure</c> 里加自己的。冻结后只读。</summary>
public sealed partial class FormRegistry : IFormRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<FormDefinition> _forms = [];

    /// <inheritdoc />
    public string Name => "forms";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<FormDefinition> All => _forms;

    /// <inheritdoc />
    public void Add(string name, string action, string method = "post") => Add(RegistrySet.CorePluginId, name, action, method);

    /// <inheritdoc />
    public FormDefinition? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _forms.Find(f => f.Name == name);
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void Add(string pluginId, string name, string action, string method)
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("表单注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记");
        }

        if (string.IsNullOrWhiteSpace(name) || !NamePattern().IsMatch(name))
        {
            throw new ArgumentException($"表单名「{name}」不合法：小写字母开头，只能含小写字母、数字、点、连字符", nameof(name));
        }

        if (string.IsNullOrWhiteSpace(action) || !action.StartsWith('/') || action.StartsWith("//", StringComparison.Ordinal))
        {
            throw new ArgumentException($"表单 {name} 的 action 必须是站内路径", nameof(action));
        }

        if (Find(name) is { } existing)
        {
            throw new InvalidOperationException($"表单 {name} 已由 {existing.PluginId} 登记");
        }

        _forms.Add(new FormDefinition(name, action, string.IsNullOrWhiteSpace(method) ? "post" : method.ToLowerInvariant()) { PluginId = pluginId });
    }

    [GeneratedRegex("^[a-z][a-z0-9.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    private sealed class PluginView(FormRegistry core, string pluginId) : IFormRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<FormDefinition> All => core.All;

        public void Add(string name, string action, string method = "post") => core.Add(pluginId, name, action, method);

        public FormDefinition? Find(string name) => core.Find(name);
    }
}
