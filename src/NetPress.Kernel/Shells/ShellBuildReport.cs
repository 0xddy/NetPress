namespace NetPress.Kernel.Shells;

/// <summary>构建流程里一步的耗时。</summary>
/// <param name="Step">步骤。</param>
/// <param name="Elapsed">耗时。</param>
public sealed record ShellBuildStepTiming(ShellBuildStep Step, TimeSpan Elapsed);

/// <summary>一次核心服务替换。</summary>
/// <param name="ServiceType">被替换的服务类型。</param>
/// <param name="PluginId">替换者。</param>
/// <param name="Declared">替换者是否在清单的 <c>replaces</c> 里声明了。</param>
public sealed record ServiceReplacement(string ServiceType, string PluginId, bool Declared);

/// <summary>一次插件迁移的执行情况。</summary>
/// <param name="PluginId">插件。</param>
/// <param name="Elapsed">耗时。</param>
public sealed record PluginMigrationReport(string PluginId, TimeSpan Elapsed);

/// <summary>Shell 构建报告：各步耗时、插件顺序、服务替换、告警、迁移。切换耗时实际等于构建耗时，所以每步都计时，后台据此排查慢在哪。</summary>
public sealed record ShellBuildReport
{
    /// <summary>这次构建执行的插件迁移（按顺序）。</summary>
    public IReadOnlyList<PluginMigrationReport> Migrations { get; init; } = [];

    /// <summary>各步耗时，按执行顺序。</summary>
    public required IReadOnlyList<ShellBuildStepTiming> Steps { get; init; }

    /// <summary>总耗时。</summary>
    public required TimeSpan Total { get; init; }

    /// <summary>插件加载顺序（<c>id@version</c>）。</summary>
    public required IReadOnlyList<string> PluginOrder { get; init; }

    /// <summary>核心服务替换记录。</summary>
    public required IReadOnlyList<ServiceReplacement> ReplacedServices { get; init; }

    /// <summary>告警：版本不一致、未声明的替换、钩子约束指向不存在的处理器等。</summary>
    public required IReadOnlyList<string> Warnings { get; init; }
}
