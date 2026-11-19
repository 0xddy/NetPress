using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using Json.Schema;
using NetPress.Abilities;
using NetPress.Kernel.Shells;

namespace NetPress.Api.Abilities;

/// <summary>每个 Shell 的可调用操作注册表，在构建期编译 schema，冻结后供请求共享。</summary>
public sealed partial class AbilityRegistry : IAbilityRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<AbilityDefinition> _definitions = [];
    private readonly Dictionary<string, CompiledAbility> _compiled = new(StringComparer.Ordinal);
    private readonly ReadOnlyCollection<AbilityDefinition> _view;

    /// <summary>创建空注册表。</summary>
    public AbilityRegistry() => _view = _definitions.AsReadOnly();

    /// <inheritdoc />
    public string Name => "abilities";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<AbilityDefinition> All => _view;

    /// <inheritdoc />
    public AbilityDefinition? Find(string name) => Get(name)?.Definition;

    /// <inheritdoc />
    public void Add(AbilityDefinition definition) => Add(RegistrySet.CorePluginId, definition);

    /// <inheritdoc />
    public bool Remove(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        EnsureWritable();
        if (!_compiled.Remove(name))
        {
            return false;
        }

        _definitions.RemoveAll(definition => definition.Name == name);
        return true;
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    internal CompiledAbility? Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _compiled.GetValueOrDefault(name);
    }

    private void Add(string pluginId, AbilityDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        EnsureWritable();
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Name);
        if (!AbilityName().IsMatch(definition.Name))
        {
            throw new ArgumentException("操作名须以小写字母开头，长度不超过 128，只含小写字母、数字、点、下划线和连字符", nameof(definition)); // i18n: ignore — Shell 构建期开发者诊断。
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Description);
        ArgumentNullException.ThrowIfNull(definition.Execute);
        ArgumentNullException.ThrowIfNull(definition.RequiredCapabilities);
        foreach (var capability in definition.RequiredCapabilities)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        }

        if (Find(definition.Name) is { } existing)
        {
            throw new InvalidOperationException($"操作 {definition.Name} 已由 {existing.PluginId} 登记"); // i18n: ignore — Shell 构建期开发者诊断。
        }

        var snapshot = definition with
        {
            PluginId = pluginId,
            InputSchema = definition.InputSchema.Clone(),
            OutputSchema = definition.OutputSchema.Clone(),
            RequiredCapabilities = Array.AsReadOnly(definition.RequiredCapabilities.ToArray()),
        };
        var compiled = new CompiledAbility(snapshot, Build(snapshot.InputSchema), Build(snapshot.OutputSchema));
        _compiled.Add(snapshot.Name, compiled);
        _definitions.Add(snapshot);
    }

    private static JsonSchema Build(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object
            || !schema.TryGetProperty("type", out var type)
            || type.ValueKind != JsonValueKind.String
            || type.GetString() != "object")
        {
            throw new ArgumentException("操作的输入和输出 schema 必须声明根类型为 object", nameof(schema)); // i18n: ignore — Shell 构建期开发者诊断。
        }

        // 每份 schema 使用独立注册表，引用只解析已提供的定义，不下载外部文档。
        return JsonSchema.Build(schema, new BuildOptions
        {
            Dialect = Dialect.Draft202012,
            SchemaRegistry = new SchemaRegistry
            {
                Fetch = static (_, _) => throw new InvalidOperationException("操作 schema 不支持外部引用，请使用本地 $defs"), // i18n: ignore — Shell 构建期开发者诊断。
            },
        });
    }

    private void EnsureWritable()
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("操作注册表已冻结，只能在 Shell 构建期登记或移除"); // i18n: ignore — Shell 构建期开发者诊断。
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex AbilityName();

    internal sealed record CompiledAbility(AbilityDefinition Definition, JsonSchema Input, JsonSchema Output);

    private sealed class PluginView(AbilityRegistry core, string pluginId) : IAbilityRegistry
    {
        public string Name => core.Name;
        public IReadOnlyList<AbilityDefinition> All => core.All;
        public AbilityDefinition? Find(string name) => core.Find(name);
        public void Add(AbilityDefinition definition) => core.Add(pluginId, definition);
        public bool Remove(string name) => core.Remove(name);
    }
}
