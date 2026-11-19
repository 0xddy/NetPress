using NetPress.Assets;
using NetPress.Blocks;
using NetPress.Hooks;
using NetPress.Kernel.Shells;
using NetPress.Liquid;
using NetPress.Themes;
using NetPress.Theming.Assets;
using NetPress.Theming.Liquid;

namespace NetPress.Theming.Assemblies;

/// <summary>主题程序集登记的、运行时要读的东西（样板目录）。</summary>
public interface IThemeExtensions : IRegistry
{
    /// <summary>额外的样板目录（绝对路径），按登记顺序。</summary>
    IReadOnlyList<string> PatternDirectories { get; }
}

/// <summary>主题扩展注册表，每个 Shell 一份；冻结后只读。</summary>
public sealed class ThemeExtensionRegistry : IThemeExtensions, IFreezableRegistry
{
    private readonly List<string> _patternDirectories = [];

    /// <summary>本 Shell 构建时解析的主题链；配置、资源与运行时使用同一份目录快照。</summary>
    internal IReadOnlyList<ThemeInfo> Chain { get; init; } = [];

    /// <summary>主题链无法解析时，留给运行时报告的原因。</summary>
    internal string? ChainError { get; init; }

    /// <inheritdoc />
    public string Name => "theme-extensions";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<string> PatternDirectories => _patternDirectories;

    /// <summary>加一个样板目录（绝对路径）。</summary>
    /// <param name="directory">目录。</param>
    public void AddPatternDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (IsFrozen)
        {
            throw new InvalidOperationException("主题扩展注册表已冻结，只能在 Theme.Configure 里登记");
        }

        if (!_patternDirectories.Contains(directory, StringComparer.OrdinalIgnoreCase))
        {
            _patternDirectories.Add(directory);
        }
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;
}

/// <summary>某个主题视角的 <see cref="IThemeBuilder"/>：登记都记在主题 ID 名下；<paramref name="assetVersion"/> 是资源地址的版本段（缺省为主题版本）。</summary>
internal sealed class ThemeBuilder(ThemeContext theme, PluginContext plugin, IHookRegistrar hooks, RegistrySet registries, string? assetVersion = null) : IThemeBuilder
{
    public ThemeContext Theme => theme;

    public ILiquidRegistry Liquid => registries.Get<ILiquidRegistry>(plugin);

    public IBlockStyleRegistry Blocks
    {
        get
        {
            try
            {
                return registries.Get<IBlockStyleRegistry>(plugin);
            }
            catch (KeyNotFoundException ex)
            {
                throw new InvalidOperationException("区块样式注册表不可用：区块子系统没有启用", ex);
            }
        }
    }

    public IPatternRegistry Patterns => new PatternView(registries.Get<ThemeExtensionRegistry>(), theme.Directory);

    public IAssetRegistry Assets => new ThemeAssetView((AssetRegistry)registries.Get<IAssetRegistry>(), theme, assetVersion);

    public IHookRegistrar Hooks => new ThemeHookRegistrar(hooks, theme.Id);

    private sealed class PatternView(ThemeExtensionRegistry registry, string themeDirectory) : IPatternRegistry
    {
        public string Name => registry.Name;

        public IReadOnlyList<string> Directories => registry.PatternDirectories;

        public void AddDirectory(string relativePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
            var root = Path.GetFullPath(themeDirectory);
            var full = Path.GetFullPath(Path.Combine(root, relativePath));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"样板目录「{relativePath}」必须在主题目录里", nameof(relativePath));
            }

            registry.AddPatternDirectory(full);
        }
    }
}

/// <summary>主题视角的资源注册表：来源 <c>assets/x</c> 换成带资源版本段（<paramref name="assetVersion"/>，缺省为主题版本）的地址；主题可以重新登记自动登记的 <c>{id}</c> / <c>{id}-script</c>。</summary>
internal sealed class ThemeAssetView(AssetRegistry core, ThemeContext theme, string? assetVersion = null) : IAssetRegistry
{
    public string Name => core.Name;

    public IReadOnlyList<AssetDefinition> All => core.All;

    public AssetDefinition? Find(string handle) => core.Find(handle);

    public void Style(string handle, string source, IReadOnlyList<string>? dependsOn = null, string? version = null, bool always = false, string? media = null, IReadOnlyDictionary<string, string>? attributes = null)
        => Add(AssetKind.Style, handle, source, dependsOn, version, always, inHead: false, media, attributes);

    public void Script(string handle, string source, IReadOnlyList<string>? dependsOn = null, string? version = null, bool always = false, bool inHead = false, IReadOnlyDictionary<string, string>? attributes = null)
        => Add(AssetKind.Script, handle, source, dependsOn, version, always, inHead, media: null, attributes);

    public void Module(string handle, string source, IReadOnlyList<string>? dependsOn = null, string? version = null, bool always = false, IReadOnlyDictionary<string, string>? attributes = null)
        => Add(AssetKind.Module, handle, source, dependsOn, version, always, inHead: false, media: null, attributes);

    private void Add(AssetKind kind, string handle, string source, IReadOnlyList<string>? dependsOn, string? version, bool always, bool inHead, string? media, IReadOnlyDictionary<string, string>? attributes)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        string url;
        string? resolvedVersion = version;
        var normalized = source.Replace('\\', '/');
        if (normalized.StartsWith("assets/", StringComparison.Ordinal) && normalized.Length > "assets/".Length && !normalized.Split('/').Any(static s => s is ".." or "" or "."))
        {
            url = ThemeRuntime.AssetUrl(theme.Id, assetVersion ?? theme.Version.ToNormalizedString(), normalized["assets/".Length..]);
        }
        else if (normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || normalized.StartsWith("//", StringComparison.Ordinal))
        {
            url = source;
        }
        else if (normalized.StartsWith('/'))
        {
            url = source;
            resolvedVersion ??= theme.Version.ToNormalizedString();
        }
        else
        {
            throw new ArgumentException($"主题资源来源「{source}」不合法：写 assets/…（主题目录下的文件）、站内路径或绝对 URL", nameof(source));
        }

        core.Add(
            new AssetDefinition
            {
                Handle = handle,
                Kind = kind,
                Url = url,
                PluginId = theme.Id,
                Version = resolvedVersion,
                DependsOn = dependsOn ?? [],
                Always = always,
                InHead = inHead,
                Media = media,
                Attributes = attributes ?? new Dictionary<string, string>(StringComparer.Ordinal),
            },
            replace: true);
    }
}

/// <summary>主题的钩子注册器：只放行呈现类钩子（<c>render.*</c>、<c>assets.*</c>），其余抛异常；移除照常（子主题摘父主题的处理器）。</summary>
internal sealed class ThemeHookRegistrar(IHookRegistrar inner, string themeId) : IHookRegistrar
{
    public void On<TArgs>(ActionHook<TArgs> hook, ActionHandler<TArgs> handler, int priority = HookPriority.Default, string? id = null, IReadOnlyList<string>? before = null, IReadOnlyList<string>? after = null)
    {
        Check(hook);
        inner.On(hook, handler, priority, id, before, after);
    }

    public void On<TArgs, THandler>(ActionHook<TArgs> hook, int priority = HookPriority.Default, string? id = null, IReadOnlyList<string>? before = null, IReadOnlyList<string>? after = null)
        where THandler : class, IActionHandler<TArgs>
    {
        Check(hook);
        inner.On<TArgs, THandler>(hook, priority, id, before, after);
    }

    public void Filter<TValue, TArgs>(FilterHook<TValue, TArgs> hook, FilterHandler<TValue, TArgs> handler, int priority = HookPriority.Default, string? id = null, IReadOnlyList<string>? before = null, IReadOnlyList<string>? after = null)
    {
        Check(hook);
        inner.Filter(hook, handler, priority, id, before, after);
    }

    public void FilterAsync<TValue, TArgs>(AsyncFilterHook<TValue, TArgs> hook, AsyncFilterHandler<TValue, TArgs> handler, int priority = HookPriority.Default, string? id = null, IReadOnlyList<string>? before = null, IReadOnlyList<string>? after = null)
    {
        Check(hook);
        inner.FilterAsync(hook, handler, priority, id, before, after);
    }

    public void Takeover<TArgs, TResult>(TakeoverHook<TArgs, TResult> hook, TakeoverHandler<TArgs, TResult> handler, int priority = HookPriority.Default, string? id = null, IReadOnlyList<string>? before = null, IReadOnlyList<string>? after = null)
    {
        Check(hook);
        inner.Takeover(hook, handler, priority, id, before, after);
    }

    public void Remove(string handlerId) => inner.Remove(handlerId);

    private void Check(HookKey hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        if (!hook.Name.StartsWith("render.", StringComparison.Ordinal) && !hook.Name.StartsWith("assets.", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"主题 {themeId} 不能挂 {hook.Name}：主题只能挂呈现类钩子（render.*、assets.*），需要功能请写插件");
        }
    }
}
