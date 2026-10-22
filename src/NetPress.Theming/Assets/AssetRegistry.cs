using System.Text.RegularExpressions;
using NetPress.Assets;
using NetPress.Kernel.Shells;

namespace NetPress.Theming.Assets;

/// <summary>
/// 核心的资源注册表，每个 Shell 一份：构建期先登记主题链的约定资源（<c>assets/main.css</c> / <c>assets/main.js</c>），
/// 再由插件在 <c>Configure</c> 里登记自己的；冻结后只读。插件视角的登记把相对路径换成带版本段的站内地址。
/// </summary>
public sealed partial class AssetRegistry : IAssetRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    /// <summary>插件静态资源地址前缀：<c>/_plugins/{id}/{version}/…</c> → 插件目录下的 <c>wwwroot/…</c>。</summary>
    public const string PluginPrefix = "/_plugins/";

    private readonly List<AssetDefinition> _assets = [];
    private readonly Dictionary<string, AssetDefinition> _byHandle = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => "assets";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<AssetDefinition> All => _assets;

    /// <inheritdoc />
    public AssetDefinition? Find(string handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        return _byHandle.GetValueOrDefault(handle);
    }

    /// <inheritdoc />
    public void Style(string handle, string source, IReadOnlyList<string>? dependsOn = null, string? version = null, bool always = false, string? media = null, IReadOnlyDictionary<string, string>? attributes = null)
        => Add(Core, AssetKind.Style, handle, source, dependsOn, version, always, inHead: false, media, attributes);

    /// <inheritdoc />
    public void Script(string handle, string source, IReadOnlyList<string>? dependsOn = null, string? version = null, bool always = false, bool inHead = false, IReadOnlyDictionary<string, string>? attributes = null)
        => Add(Core, AssetKind.Script, handle, source, dependsOn, version, always, inHead, media: null, attributes);

    /// <inheritdoc />
    public void Module(string handle, string source, IReadOnlyList<string>? dependsOn = null, string? version = null, bool always = false, IReadOnlyDictionary<string, string>? attributes = null)
        => Add(Core, AssetKind.Module, handle, source, dependsOn, version, always, inHead: false, media: null, attributes);

    /// <summary>登记一条地址已经定好的资源（主题链的约定资源、核心资源）。</summary>
    /// <param name="definition">定义。</param>
    public void Add(AssetDefinition definition) => Add(definition, replace: false);

    /// <summary>登记；<paramref name="replace"/> 时允许覆盖核心自动登记的同句柄资源（主题程序集重新登记 <c>{id}</c> / <c>{id}-script</c>）。</summary>
    /// <param name="definition">定义。</param>
    /// <param name="replace">是否覆盖核心登记的同句柄资源。</param>
    public void Add(AssetDefinition definition, bool replace)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (IsFrozen)
        {
            throw new InvalidOperationException("资源注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记");
        }

        if (replace && _byHandle.TryGetValue(definition.Handle, out var replaced) && replaced.PluginId == RegistrySet.CorePluginId)
        {
            _assets.Remove(replaced);
            _byHandle.Remove(definition.Handle);
        }

        if (!HandlePattern().IsMatch(definition.Handle))
        {
            throw new ArgumentException($"资源句柄「{definition.Handle}」不合法：小写字母或数字开头，只能含小写字母、数字、点、连字符、下划线", nameof(definition));
        }

        if (_byHandle.TryGetValue(definition.Handle, out var existing))
        {
            throw new InvalidOperationException($"资源 {definition.Handle} 已由 {existing.PluginId} 登记");
        }

        foreach (var dependency in definition.DependsOn)
        {
            if (!HandlePattern().IsMatch(dependency))
            {
                throw new ArgumentException($"资源 {definition.Handle} 的依赖「{dependency}」不是合法句柄", nameof(definition));
            }
        }

        foreach (var (name, _) in definition.Attributes)
        {
            if (!AttributePattern().IsMatch(name))
            {
                throw new ArgumentException($"资源 {definition.Handle} 的属性名「{name}」不合法", nameof(definition));
            }
        }

        _assets.Add(definition);
        _byHandle[definition.Handle] = definition;
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin);
    }

    /// <summary>把来源换成最终地址与默认版本：<c>wwwroot/x</c> → 带版本段的插件地址（版本为空）；<c>/x</c> → 原样 + 插件版本；外链 → 原样。</summary>
    internal static (string Url, string? Version) Resolve(PluginContext? plugin, string source, string? version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("//", StringComparison.Ordinal))
        {
            return (source, version);
        }

        if (source.StartsWith('/'))
        {
            return (source, version ?? plugin?.Version.ToNormalizedString());
        }

        var normalized = source.Replace('\\', '/');
        if (plugin is null || !normalized.StartsWith("wwwroot/", StringComparison.Ordinal) || normalized.Length <= "wwwroot/".Length || normalized.Split('/').Any(static s => s is ".." or "" or "."))
        {
            throw new ArgumentException($"资源来源「{source}」不合法：插件目录下的文件写成 wwwroot/… ，或者用站内路径、绝对 URL", nameof(source));
        }

        return ($"{PluginPrefix}{plugin.Id}/{plugin.Version.ToNormalizedString()}/{normalized["wwwroot/".Length..]}", version);
    }

    private static PluginContext? Core => null;

    private void Add(PluginContext? plugin, AssetKind kind, string handle, string source, IReadOnlyList<string>? dependsOn, string? version, bool always, bool inHead, string? media, IReadOnlyDictionary<string, string>? attributes)
    {
        ArgumentNullException.ThrowIfNull(handle);
        var (url, resolvedVersion) = Resolve(plugin, source, version);
        Add(new AssetDefinition
        {
            Handle = handle,
            Kind = kind,
            Url = url,
            PluginId = plugin?.Id ?? RegistrySet.CorePluginId,
            Version = resolvedVersion,
            DependsOn = dependsOn ?? [],
            Always = always,
            InHead = inHead,
            Media = media,
            Attributes = attributes ?? new Dictionary<string, string>(StringComparer.Ordinal),
        });
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]*$")]
    private static partial Regex HandlePattern();

    [GeneratedRegex("^[a-z][a-z0-9-]*$")]
    private static partial Regex AttributePattern();

    private sealed class PluginView(AssetRegistry core, PluginContext plugin) : IAssetRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<AssetDefinition> All => core.All;

        public AssetDefinition? Find(string handle) => core.Find(handle);

        public void Style(string handle, string source, IReadOnlyList<string>? dependsOn = null, string? version = null, bool always = false, string? media = null, IReadOnlyDictionary<string, string>? attributes = null)
            => core.Add(plugin, AssetKind.Style, handle, source, dependsOn, version, always, inHead: false, media, attributes);

        public void Script(string handle, string source, IReadOnlyList<string>? dependsOn = null, string? version = null, bool always = false, bool inHead = false, IReadOnlyDictionary<string, string>? attributes = null)
            => core.Add(plugin, AssetKind.Script, handle, source, dependsOn, version, always, inHead, media: null, attributes);

        public void Module(string handle, string source, IReadOnlyList<string>? dependsOn = null, string? version = null, bool always = false, IReadOnlyDictionary<string, string>? attributes = null)
            => core.Add(plugin, AssetKind.Module, handle, source, dependsOn, version, always, inHead: false, media: null, attributes);
    }
}
