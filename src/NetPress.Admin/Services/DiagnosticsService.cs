using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;

namespace NetPress.Admin.Services;

/// <summary>Shell 构建一步的耗时，带相对最长步骤的百分比（画横向条用）。</summary>
/// <param name="Step">步骤名（枚举名，如 <c>ConfigureServices</c>）。</param>
/// <param name="ElapsedMs">耗时毫秒。</param>
/// <param name="Percent">相对本次构建最长一步的百分比（0–100）。</param>
/// <param name="Slowest">是不是这次构建最慢的一步。</param>
public sealed record DiagnosticsStepRow(string Step, double ElapsedMs, int Percent, bool Slowest);

/// <summary>诊断页「运行时」分组（35 P25）的数据。</summary>
/// <param name="Version">站点描述版本。</param>
/// <param name="BuiltAt">构建完成时间。</param>
/// <param name="SafeMode">是否安全模式。</param>
/// <param name="SafeModeStep">安全模式的失败步骤；正常时为 <see langword="null"/>。</param>
/// <param name="SafeModePlugin">安全模式失败所在的插件；与插件无关或正常时为 <see langword="null"/>。</param>
/// <param name="SafeModeMessage">安全模式的原因；正常时为 <see langword="null"/>。</param>
/// <param name="Steps">各步耗时，按执行顺序。</param>
/// <param name="TotalMs">构建总耗时毫秒。</param>
/// <param name="PluginOrder">插件加载顺序（<c>id@version</c>）。</param>
/// <param name="SkippedSuspended">链里没有、因被熔断暂停而跳过的插件。</param>
/// <param name="ReplacedServices">核心服务替换。</param>
/// <param name="Warnings">构建期告警。</param>
/// <param name="Migrations">这次构建执行的插件迁移。</param>
/// <param name="RetiredAlive">已下线但尚未被回收的旧 Shell 数。</param>
public sealed record DiagnosticsShellModel(
    long Version,
    DateTimeOffset BuiltAt,
    bool SafeMode,
    ShellBuildStep? SafeModeStep,
    string? SafeModePlugin,
    string? SafeModeMessage,
    IReadOnlyList<DiagnosticsStepRow> Steps,
    double TotalMs,
    IReadOnlyList<string> PluginOrder,
    IReadOnlyList<DiagnosticsSuspendedRow> SkippedSuspended,
    IReadOnlyList<ServiceReplacement> ReplacedServices,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<PluginMigrationReport> Migrations,
    int RetiredAlive);

/// <summary>钩子表的一行：登记信息 + 运行统计（没开统计时计数全为零）。</summary>
/// <param name="Id">完整 ID（<c>{插件ID}.{名字}</c>）。</param>
/// <param name="Hook">所在的钩子或带键槽位。</param>
/// <param name="PluginId">注册它的插件。</param>
/// <param name="Kind">钩子类型。</param>
/// <param name="Priority">优先级，越小越早。</param>
/// <param name="Before">必须排在这些处理器之前。</param>
/// <param name="After">必须排在这些处理器之后。</param>
/// <param name="RemovedBy">被哪个插件移除；未移除为 <see langword="null"/>。</param>
/// <param name="Calls">调用次数。</param>
/// <param name="Errors">错误次数。</param>
/// <param name="TotalMs">累计耗时毫秒。</param>
/// <param name="AverageMs">平均耗时毫秒。</param>
public sealed record DiagnosticsHookRow(
    string Id,
    string Hook,
    string PluginId,
    HookKind Kind,
    int Priority,
    IReadOnlyList<string> Before,
    IReadOnlyList<string> After,
    string? RemovedBy,
    long Calls,
    long Errors,
    double TotalMs,
    double AverageMs);

/// <summary>诊断页「钩子」分组的数据：已按当前筛选 / 排序处理过。</summary>
/// <param name="CollectsStatistics">是否在统计调用次数与耗时。</param>
/// <param name="Handlers">筛选 / 排序后的处理器。</param>
/// <param name="Warnings">冻结期告警。</param>
/// <param name="HookNames">全部出现过的钩子名（筛选下拉用）。</param>
/// <param name="PluginIds">全部出现过的插件 ID（筛选下拉用）。</param>
/// <param name="SelectedHook">当前按钩子筛选的值；未筛选为 <see langword="null"/>。</param>
/// <param name="SelectedPlugin">当前按插件筛选的值；未筛选为 <see langword="null"/>。</param>
/// <param name="OnlyErrors">只看出错的处理器。</param>
/// <param name="Sort">排序键：<c>duration</c>（缺省）、<c>errors</c>、<c>calls</c>、<c>name</c>。</param>
/// <param name="TotalCount">筛选前的处理器总数。</param>
/// <param name="ErrorCount">筛选前出错的处理器数。</param>
public sealed record DiagnosticsHooksModel(
    bool CollectsStatistics,
    IReadOnlyList<DiagnosticsHookRow> Handlers,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> HookNames,
    IReadOnlyList<string> PluginIds,
    string? SelectedHook,
    string? SelectedPlugin,
    bool OnlyErrors,
    string Sort,
    int TotalCount,
    int ErrorCount);

/// <summary>一个注册表条目：声明类型、实现类型。</summary>
/// <param name="Type">声明类型名。</param>
/// <param name="Implementation">实例类型名。</param>
public sealed record DiagnosticsRegistryRow(string Type, string Implementation);

/// <summary>按插件分组的注册表。</summary>
/// <param name="PluginId">开放它的插件（核心注册表是 <c>netpress</c>）。</param>
/// <param name="Entries">这个插件开放的注册表。</param>
public sealed record DiagnosticsRegistryGroup(string PluginId, IReadOnlyList<DiagnosticsRegistryRow> Entries);

/// <summary>区块注册表里的一个区块。</summary>
/// <param name="Name">区块名（<c>命名空间/名字</c>）。</param>
/// <param name="Title">显示名。</param>
/// <param name="PluginId">登记它的插件（核心区块是 <c>netpress</c>）。</param>
public sealed record DiagnosticsBlockRow(string Name, string Title, string PluginId);

/// <summary>诊断页「加载器」分组的数据。</summary>
/// <param name="Loaded">当前在用的动态加载插件。</param>
/// <param name="Unloaded">已卸载的上下文。</param>
/// <param name="Leaked">卸载超过宽限期仍未回收的个数（不为零时建议重启进程）。</param>
public sealed record DiagnosticsLoaderModel(IReadOnlyList<string> Loaded, IReadOnlyList<UnloadedContextInfo> Unloaded, int Leaked);

/// <summary>一个被熔断暂停的插件。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Name">显示名；目录里已经找不到时退回 <see cref="Id"/>。</param>
/// <param name="Version">暂停时的版本。</param>
/// <param name="Reason">暂停原因。</param>
/// <param name="SuspendedAt">暂停时间。</param>
public sealed record DiagnosticsSuspendedRow(string Id, string Name, string Version, string? Reason, DateTimeOffset? SuspendedAt);

/// <summary>诊断页「插件」分组的数据。</summary>
/// <param name="Faulted">当前 Shell 的故障窗口里已经跨过阈值的插件。</param>
/// <param name="Suspended">被熔断暂停的插件。</param>
/// <param name="Trips">本进程熔断过几次。</param>
/// <param name="Updates">上次检查到的可用更新。</param>
/// <param name="Observations">更新后的观察期。</param>
/// <param name="Installed">已安装的插件包（装了不等于启用）。</param>
/// <param name="Problems">插件目录发现时的问题。</param>
public sealed record DiagnosticsPluginsModel(
    IReadOnlyList<string> Faulted,
    IReadOnlyList<DiagnosticsSuspendedRow> Suspended,
    int Trips,
    IReadOnlyList<PluginUpdateInfo> Updates,
    IReadOnlyList<PluginUpdateObservation> Observations,
    IReadOnlyList<InstalledPackageInfo> Installed,
    IReadOnlyList<PluginDiscoveryProblem> Problems);

/// <summary>诊断页「选项」分组的数据（配置节 <c>Plugins</c>，只读）。</summary>
/// <param name="AllowRuntimeInstall">是否允许运行期装 / 卸 / 更新插件；假即不可变部署模式。</param>
/// <param name="AutoSuspend">出错达到阈值时是否自动停用插件。</param>
/// <param name="UpdateCheckIntervalSeconds">定时检查更新的间隔秒数；≤0 为关闭。</param>
/// <param name="UpdateObservationPeriodSeconds">更新后的观察期秒数。</param>
/// <param name="SyncPackages">是否把包同步到共享存储供其他节点取。</param>
public sealed record DiagnosticsOptionsModel(bool AllowRuntimeInstall, bool AutoSuspend, double UpdateCheckIntervalSeconds, double UpdateObservationPeriodSeconds, bool SyncPackages);

/// <summary>诊断页（照 WordPress site-health.php）整页数据：运行时、钩子、注册表、加载器、插件、选项，与当前标签（「状态」或「信息」）。</summary>
/// <param name="Shell">运行时。</param>
/// <param name="Hooks">钩子。</param>
/// <param name="Registries">注册表，按插件分组。</param>
/// <param name="Blocks">区块注册表里的区块，按登记顺序。</param>
/// <param name="Loader">加载器。</param>
/// <param name="Plugins">插件健康。</param>
/// <param name="Options">运行选项。</param>
/// <param name="Tab">当前标签：<c>status</c>（状态，缺省）或 <c>debug</c>（信息）。</param>
public sealed record DiagnosticsModel(
    DiagnosticsShellModel Shell,
    DiagnosticsHooksModel Hooks,
    IReadOnlyList<DiagnosticsRegistryGroup> Registries,
    IReadOnlyList<DiagnosticsBlockRow> Blocks,
    DiagnosticsLoaderModel Loader,
    DiagnosticsPluginsModel Plugins,
    DiagnosticsOptionsModel Options,
    string Tab)
{
    /// <summary>「状态」标签。</summary>
    public const string StatusTab = "status";

    /// <summary>「信息」标签（同 WordPress 的 <c>?tab=debug</c>）。</summary>
    public const string DebugTab = "debug";

    /// <summary>标签键，按呈现顺序（也是 <c>?tab=</c> 认得的值）。</summary>
    public static readonly IReadOnlyList<string> Tabs = [StatusTab, DebugTab];

    /// <summary>钩子目录：SDK 与已启用插件声明的全部钩子（不管有没有人订阅），按名字排。</summary>
    public IReadOnlyList<DiagnosticsCatalogRow> HookCatalog { get; init; } = [];
}

/// <summary>钩子目录的一行。</summary>
/// <param name="Name">字符串名。</param>
/// <param name="Kind">种类。</param>
/// <param name="Keyed">是否带键。</param>
/// <param name="Handlers">订阅数（带键的连各槽位）。</param>
/// <param name="Summary">说明（代码用反引号）。</param>
/// <param name="WordPress">对应的 WordPress 钩子。</param>
public sealed record DiagnosticsCatalogRow(string Name, HookKind Kind, bool Keyed, int Handlers, string Summary, IReadOnlyList<string> WordPress);

/// <summary>
/// 组装诊断页（35 P25）的数据：直接读 <see cref="ShellHost"/> 与插件子系统的快照，不经 REST（后台在同一进程里，没必要再绕一次 HTTP）。
/// 取数逻辑照抄 <c>NetPress.Api.Endpoints.DiagnosticsEndpoints</c>（它们都是对同一批 Kernel 类型的只读组装），这里按后台页面要的形状重新拼。
/// 请求作用域。
/// </summary>
public sealed class DiagnosticsService(
    ShellHost shells,
    PluginCircuitBreaker breaker,
    IPluginUpdater updater,
    IPluginStateStore states,
    IPluginInstaller installer,
    IPluginCatalog catalog,
    NetPress.Blocks.IBlockRegistry blocks,
    IOptions<PluginOptions> options,
    TimeProvider time,
    IStringLocalizerFactory localizers)
{
    /// <summary>排序键。</summary>
    public static class HookSort
    {
        /// <summary>按总耗时（缺省）。</summary>
        public const string Duration = "duration";

        /// <summary>按错误数。</summary>
        public const string Errors = "errors";

        /// <summary>按调用次数。</summary>
        public const string Calls = "calls";

        /// <summary>按钩子名称。</summary>
        public const string Name = "name";
    }

    /// <summary>组装整页数据。</summary>
    /// <param name="query">地址状态：<c>tab</c> 选标签，「信息」里的钩子表另认 <c>hook</c> / <c>plugin</c> / <c>onlyErrors</c> / <c>sort</c>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>整页数据。</returns>
    public async Task<DiagnosticsModel> LoadAsync(ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await catalog.RefreshAsync(cancellationToken);
        var tab = query.Text("tab") is { } requested && DiagnosticsModel.Tabs.Contains(requested) ? requested : DiagnosticsModel.Tabs[0];
        var plugins = await DescribePluginsAsync(cancellationToken);
        var shell = DescribeShell(plugins.Suspended);
        var hooks = DescribeHooks(query);
        var registries = DescribeRegistries();
        var loader = DescribeLoader();
        var settings = options.Value;
        var optionsModel = new DiagnosticsOptionsModel(
            settings.AllowRuntimeInstall,
            settings.AutoSuspend,
            settings.UpdateCheckInterval.TotalSeconds,
            settings.UpdateObservationPeriod.TotalSeconds,
            settings.SyncPackages);
        return new DiagnosticsModel(shell, hooks, registries, DescribeBlocks(), loader, plugins, optionsModel, tab)
        {
            HookCatalog = [.. HookCatalog.ForShell(shells.Current).Select(static e => new DiagnosticsCatalogRow(e.Hook.Name, e.Hook.Kind, e.Hook.Keyed, e.Handlers, e.Hook.Summary, e.Hook.WordPress))],
        };
    }

    private DiagnosticsShellModel DescribeShell(IReadOnlyList<DiagnosticsSuspendedRow> suspended)
    {
        var snapshot = shells.Diagnostics();
        var report = snapshot.Report;
        var error = shells.SafeMode?.Error;
        var maxMs = report.Steps.Count == 0 ? 0 : report.Steps.Max(static s => s.Elapsed.TotalMilliseconds);
        var steps = report.Steps
            .Select(s => new DiagnosticsStepRow(
                s.Step.ToString(),
                s.Elapsed.TotalMilliseconds,
                maxMs <= 0 ? 0 : (int)Math.Round(s.Elapsed.TotalMilliseconds / maxMs * 100, MidpointRounding.AwayFromZero),
                maxMs > 0 && s.Elapsed.TotalMilliseconds >= maxMs))
            .ToList();
        var pluginOrderIds = report.PluginOrder.Select(static p => p[..p.IndexOf('@', StringComparison.Ordinal)]).ToHashSet(StringComparer.Ordinal);
        var skipped = suspended.Where(s => !pluginOrderIds.Contains(s.Id)).ToList();
        return new DiagnosticsShellModel(
            snapshot.Version,
            shells.Current.BuiltAt,
            snapshot.IsSafeMode,
            error?.Step,
            error?.PluginId,
            error?.Message,
            steps,
            report.Total.TotalMilliseconds,
            report.PluginOrder,
            skipped,
            report.ReplacedServices,
            report.Warnings,
            report.Migrations,
            snapshot.RetiredAlive);
    }

    private DiagnosticsHooksModel DescribeHooks(ListQuery query)
    {
        var hooks = shells.Current.Hooks;
        var statistics = hooks.Statistics().ToDictionary(static s => s.HandlerId, StringComparer.Ordinal);
        var all = hooks.Handlers
            .OrderBy(static h => h.Hook.ToString(), StringComparer.Ordinal)
            .ThenBy(static h => h.Priority)
            .ThenBy(static h => h.Id, StringComparer.Ordinal)
            .Select(h => Describe(h, statistics.GetValueOrDefault(h.Id)))
            .ToList();

        var hookNames = all.Select(static h => h.Hook).Distinct(StringComparer.Ordinal).OrderBy(static h => h, StringComparer.Ordinal).ToList();
        var pluginIds = all.Select(static h => h.PluginId).Distinct(StringComparer.Ordinal).OrderBy(static h => h, StringComparer.Ordinal).ToList();
        var selectedHook = query.Text("hook");
        var selectedPlugin = query.Text("plugin");
        var onlyErrors = query.Text("onlyErrors") == "1";
        var sort = query.Text("sort") switch
        {
            HookSort.Errors => HookSort.Errors,
            HookSort.Calls => HookSort.Calls,
            HookSort.Name => HookSort.Name,
            _ => HookSort.Duration,
        };

        IEnumerable<DiagnosticsHookRow> shown = all;
        if (selectedHook is not null)
        {
            shown = shown.Where(h => h.Hook == selectedHook);
        }

        if (selectedPlugin is not null)
        {
            shown = shown.Where(h => h.PluginId == selectedPlugin);
        }

        if (onlyErrors)
        {
            shown = shown.Where(static h => h.Errors > 0);
        }

        shown = sort switch
        {
            HookSort.Errors => shown.OrderByDescending(static h => h.Errors).ThenByDescending(static h => h.TotalMs),
            HookSort.Calls => shown.OrderByDescending(static h => h.Calls).ThenByDescending(static h => h.TotalMs),
            HookSort.Name => shown.OrderBy(static h => h.Hook, StringComparer.Ordinal).ThenBy(static h => h.Priority),
            _ => shown.OrderByDescending(static h => h.TotalMs),
        };

        return new DiagnosticsHooksModel(
            hooks.CollectsStatistics,
            [.. shown],
            hooks.Warnings,
            hookNames,
            pluginIds,
            selectedHook,
            selectedPlugin,
            onlyErrors,
            sort,
            all.Count,
            all.Count(static h => h.Errors > 0));
    }

    private static DiagnosticsHookRow Describe(HookHandlerInfo info, HookHandlerStatistics? statistics)
    {
        var calls = statistics?.Calls ?? 0;
        var total = statistics?.TotalTime.TotalMilliseconds ?? 0;
        return new DiagnosticsHookRow(
            info.Id,
            info.Hook.ToString(),
            info.PluginId,
            info.Kind,
            info.Priority,
            info.Before,
            info.After,
            info.RemovedBy,
            calls,
            statistics?.Errors ?? 0,
            total,
            calls == 0 ? 0 : total / calls);
    }

    private IReadOnlyList<DiagnosticsRegistryGroup> DescribeRegistries() =>
        [.. shells.Current.Registries.Entries
            .GroupBy(static e => e.PluginId, StringComparer.Ordinal)
            .OrderBy(static g => g.Key, StringComparer.Ordinal)
            .Select(static g => new DiagnosticsRegistryGroup(
                g.Key,
                [.. g
                    .Select(static e => new DiagnosticsRegistryRow(e.DeclaredType.FullName ?? e.DeclaredType.Name, e.Instance.GetType().FullName ?? e.Instance.GetType().Name))
                    .OrderBy(static r => r.Type, StringComparer.Ordinal)]))];

    private IReadOnlyList<DiagnosticsBlockRow> DescribeBlocks() =>
        [.. blocks.All.Select(b => new DiagnosticsBlockRow(b.Name, localizers.Create(b.PluginId, string.Empty)[b.Title].Value, b.PluginId))];

    private DiagnosticsLoaderModel DescribeLoader()
    {
        var loader = shells.Diagnostics().Loader;
        return new DiagnosticsLoaderModel(loader.Loaded, loader.Unloaded, loader.CountLeaked(time.GetUtcNow(), PluginLoader.LeakGracePeriod));
    }

    private async Task<DiagnosticsPluginsModel> DescribePluginsAsync(CancellationToken cancellationToken)
    {
        var all = await states.LoadAsync(cancellationToken);
        var names = catalog.Plugins
            .GroupBy(static p => p.Id, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.First().Manifest.Name, StringComparer.Ordinal);
        var suspended = all.Values
            .Where(static s => s.IsSuspended)
            .OrderBy(static s => s.Id, StringComparer.Ordinal)
            .Select(s => new DiagnosticsSuspendedRow(s.Id, names.GetValueOrDefault(s.Id, s.Id), s.Version.ToNormalizedString(), s.SuspendedReason, s.SuspendedAt))
            .ToList();
        return new DiagnosticsPluginsModel(
            [.. shells.Current.Hooks.Faults.FaultedPlugins.OrderBy(static id => id, StringComparer.Ordinal)],
            suspended,
            breaker.Trips,
            updater.Available,
            updater.Observations,
            installer.Installed(),
            catalog.Problems);
    }
}
