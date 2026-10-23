using NetPress.Admin;
using NetPress.Kernel.Shells;

namespace NetPress.Kernel.Admin;

/// <summary>核心的字段编辑器注册表，每个 Shell 一份：字段类型 → 编辑组件 + 读表单；同名后登记的覆盖先登记的。冻结后只读。</summary>
public sealed class AdminFieldEditorRegistry : IAdminFieldEditorRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly Dictionary<string, AdminFieldEditor> _editors = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => "admin-field-editors";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<AdminFieldEditor> All => [.. _editors.Values];

    /// <inheritdoc />
    public AdminFieldEditor? Find(string fieldType) => fieldType is not null && _editors.TryGetValue(fieldType, out var editor) ? editor : null;

    /// <inheritdoc />
    public void Add(AdminFieldEditor editor) => Add(RegistrySet.CorePluginId, editor);

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void Add(string pluginId, AdminFieldEditor editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        if (IsFrozen)
        {
            throw new InvalidOperationException("字段编辑器注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记");
        }

        if (string.IsNullOrWhiteSpace(editor.FieldType))
        {
            throw new ArgumentException("字段类型名不能为空", nameof(editor));
        }

        if (!typeof(Microsoft.AspNetCore.Components.IComponent).IsAssignableFrom(editor.Component))
        {
            throw new ArgumentException($"字段类型「{editor.FieldType}」的编辑器 {editor.Component} 不是 Blazor 组件", nameof(editor));
        }

        _editors[editor.FieldType] = editor with { PluginId = pluginId };
    }

    private sealed class PluginView(AdminFieldEditorRegistry core, string pluginId) : IAdminFieldEditorRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<AdminFieldEditor> All => core.All;

        public AdminFieldEditor? Find(string fieldType) => core.Find(fieldType);

        public void Add(AdminFieldEditor editor) => core.Add(pluginId, editor);
    }
}
