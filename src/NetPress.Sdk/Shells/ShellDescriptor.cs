namespace NetPress.Shells;

/// <summary>
/// 站点描述：一个站点启用了哪些插件（及版本）、用哪个主题。相当于 WordPress 的 <c>active_plugins</c>，
/// 但带递增版本号，多实例时据此同步重建 Shell。
/// </summary>
public sealed record ShellDescriptor
{
    /// <summary>站点 ID。v1 只有一个站点，但所有数据与中间件按多站点设计。</summary>
    public required long SiteId { get; init; }

    /// <summary>描述版本号，每次变更递增。</summary>
    public required long Version { get; init; }

    /// <summary>启用的插件及版本，按清单顺序（内核加载时会按依赖重新排序）。</summary>
    public IReadOnlyList<PluginRef> Plugins { get; init; } = [];

    /// <summary>当前主题 ID；无头模式为 <see langword="null"/>。</summary>
    public string? Theme { get; init; }
}
