using NetPress.Admin;
using NetPress.Kernel.Shells;

namespace NetPress.Kernel.Admin;

/// <summary>核心的命令面板注册表，每个 Shell 一份。冻结后只读。</summary>
public sealed class AdminCommandRegistry : IAdminCommandRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<AdminCommand> _commands = [];
    private readonly List<string> _removed = [];

    /// <inheritdoc />
    public string Name => "admin-commands";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<AdminCommand> All => _commands;

    /// <summary>被移除的命令 ID（含核心生成的）。</summary>
    public IReadOnlyList<string> Removed => _removed;

    /// <inheritdoc />
    public void Add(AdminCommand command) => Add(RegistrySet.CorePluginId, command);

    /// <inheritdoc />
    public void Remove(string id)
    {
        EnsureWritable();
        if (!AdminMenuNames.IsValid(id))
        {
            throw new ArgumentException($"命令 ID「{id}」不合法", nameof(id));
        }

        if (!_removed.Contains(id, StringComparer.Ordinal))
        {
            _removed.Add(id);
        }
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void Add(string pluginId, AdminCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        EnsureWritable();
        if (!AdminMenuNames.IsValid(command.Id))
        {
            throw new ArgumentException($"命令 ID「{command.Id}」不合法：小写字母开头，只能含小写字母、数字、点、冒号、下划线、连字符", nameof(command));
        }

        if (string.IsNullOrWhiteSpace(command.Label))
        {
            throw new ArgumentException($"命令「{command.Id}」没有显示名", nameof(command));
        }

        if (!IsLocalUrl(command.Url))
        {
            throw new ArgumentException($"命令「{command.Id}」的地址「{command.Url}」不是站内路径", nameof(command));
        }

        if (_commands.Any(c => c.Id == command.Id))
        {
            throw new InvalidOperationException($"命令「{command.Id}」已登记过");
        }

        _commands.Add(command with { PluginId = pluginId });
    }

    /// <summary>只接受站内路径（防开放跳转）。</summary>
    private static bool IsLocalUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal) && !value.StartsWith("/\\", StringComparison.Ordinal);

    private void EnsureWritable()
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("命令面板注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记");
        }
    }

    private sealed class PluginView(AdminCommandRegistry core, string pluginId) : IAdminCommandRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<AdminCommand> All => core.All;

        public void Add(AdminCommand command) => core.Add(pluginId, command);

        public void Remove(string id) => core.Remove(id);
    }
}
