using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Api.Models;
using NetPress.Diagnostics;
using NetPress.Kernel.Diagnostics;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/admin/diagnostics</c>（<c>site:diagnostics</c>）：后台诊断页的数据源。
/// 整页一个请求（<c>/</c>），也可以只取一块（<c>/shell</c>、<c>/hooks</c>、<c>/registries</c>、<c>/loader</c>、<c>/plugins</c>）。
/// 全部是当前 Shell 的快照，读了就不再变；时间一律是毫秒的 double（<see cref="TimeSpan"/> 不直接序列化）。
/// </summary>
public static class DiagnosticsEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var diagnostics = api.MapGroup("/admin/diagnostics").WithTags("管理 · 诊断").RequireCapability(Capabilities.SiteDiagnostics);  // i18n: ignore
        diagnostics.MapGet("/", GetAllAsync).WithName("GetDiagnostics").WithSummary("整页诊断：Shell 构建、钩子表、注册表、加载器、插件健康与运行选项");  // i18n: ignore
        diagnostics.MapGet("/shell", GetShell).WithName("GetShellDiagnostics").WithSummary("当前 Shell：描述版本、构建时间、安全模式、各步耗时、插件顺序、服务替换、告警、迁移、未回收的旧 Shell 数");  // i18n: ignore
        diagnostics.MapGet("/hook-catalog", GetHookCatalog).WithName("GetHookCatalog").WithSummary("钩子目录：SDK 与已启用插件声明的全部钩子（不管有没有人订阅）——名字、种类、带键与否、值 / 参数 / 结果类型、声明位置、说明、WordPress 对应与订阅数");  // i18n: ignore
        diagnostics.MapGet("/hooks", GetHooks).WithName("GetHookDiagnostics").WithSummary("钩子表：每个处理器的钩子、插件、优先级、约束、是否被移除，以及调用次数 / 错误数 / 耗时");  // i18n: ignore
        diagnostics.MapGet("/registries", GetRegistries).WithName("GetRegistryDiagnostics").WithSummary("本 Shell 的注册表：声明类型、实例类型、开放它的插件");  // i18n: ignore
        diagnostics.MapGet("/loader", GetLoader).WithName("GetLoaderDiagnostics").WithSummary("插件加载器：已加载的上下文、已卸载的上下文及是否存活、疑似泄漏数");  // i18n: ignore
        diagnostics.MapGet("/plugins", GetPluginsAsync).WithName("GetPluginDiagnostics").WithSummary("插件健康：故障中的、被熔断暂停的、熔断次数、可用更新、观察期、已安装的包、发现问题");  // i18n: ignore
        diagnostics.MapGet("/health", GetHealth).WithName("GetHealthDiagnostics").WithSummary("组件运行健康快照：状态、错误码、失败时间与连续失败次数");  // i18n: ignore
    }

    private static async Task<IResult> GetAllAsync(
        ShellHost shells,
        PluginCircuitBreaker breaker,
        IPluginUpdater updater,
        IPluginStateStore states,
        IPluginInstaller installer,
        IPluginCatalog catalog,
        IOptions<PluginOptions> options,
        ILoggerFactory loggers,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        return Results.Ok(new DiagnosticsResponse(
            DescribeShell(shells),
            DescribeHooks(shells),
            DescribeRegistries(shells),
            DescribeLoader(shells, time),
            await DescribePluginsAsync(shells, breaker, updater, states, installer, catalog, cancellationToken),
            new DiagnosticsOptionsResponse(
                settings.AllowRuntimeInstall,
                settings.AutoSuspend,
                settings.UpdateCheckInterval.TotalSeconds,
                settings.UpdateObservationPeriod.TotalSeconds,
                settings.SyncPackages),
            DescribeHealth(shells, loggers.CreateLogger("NetPress.Api.Diagnostics"))));
    }

    private static IResult GetShell(ShellHost shells) => Results.Ok(DescribeShell(shells));

    private static IResult GetHookCatalog(ShellHost shells) =>
        Results.Ok(HookCatalog.ForShell(shells.Current).Select(static e => new HookCatalogEntryResponse(
            e.Hook.Name,
            e.Hook.Kind.ToString(),
            e.Hook.Keyed,
            e.Hook.Value,
            e.Hook.Args,
            e.Hook.Result,
            e.Hook.Owner + "." + e.Hook.Field,
            e.Hook.Assembly,
            e.Hook.Summary,
            e.Hook.WordPress,
            e.Handlers)).ToArray());

    private static IResult GetHooks(ShellHost shells) => Results.Ok(DescribeHooks(shells));

    private static IResult GetRegistries(ShellHost shells) => Results.Ok(DescribeRegistries(shells).ToArray());

    private static IResult GetLoader(ShellHost shells, TimeProvider time) => Results.Ok(DescribeLoader(shells, time));

    private static async Task<IResult> GetPluginsAsync(
        ShellHost shells,
        PluginCircuitBreaker breaker,
        IPluginUpdater updater,
        IPluginStateStore states,
        IPluginInstaller installer,
        IPluginCatalog catalog,
        CancellationToken cancellationToken) =>
        Results.Ok(await DescribePluginsAsync(shells, breaker, updater, states, installer, catalog, cancellationToken));

    private static IResult GetHealth(ShellHost shells, ILoggerFactory loggers) =>
        Results.Ok(DescribeHealth(shells, loggers.CreateLogger("NetPress.Api.Diagnostics")));

    private static DiagnosticsHealthResponse DescribeHealth(ShellHost shells, ILogger logger)
    {
        var contributions = SiteHealthEvaluator.CollectFromHost(shells, logger);
        var anyDegraded = contributions.Any(static item => item.Status == SiteHealthStatus.Degraded);
        var components = contributions.Select(static item => new DiagnosticsHealthComponentResponse(
            item.Id,
            item.Status == SiteHealthStatus.Degraded ? "degraded" : "healthy",
            item.Title,
            item.Description,
            item.ErrorCode,
            item.LastFailedAt,
            item.DegradedSince,
            item.ConsecutiveFailures,
            item.ActionUrl)).ToArray();
        return new DiagnosticsHealthResponse(anyDegraded ? "degraded" : "healthy", components);
    }

    private static DiagnosticsShellResponse DescribeShell(ShellHost shells)
    {
        var snapshot = shells.Diagnostics();
        var report = snapshot.Report;
        var error = shells.SafeMode?.Error;
        return new DiagnosticsShellResponse(
            snapshot.Version,
            shells.Current.BuiltAt,
            snapshot.IsSafeMode,
            error is null ? null : new DiagnosticsSafeModeResponse(error.Step.ToString(), error.PluginId, error.Message),
            [.. report.Steps.Select(static s => new DiagnosticsStepResponse(s.Step.ToString(), s.Elapsed.TotalMilliseconds))],
            report.Total.TotalMilliseconds,
            report.PluginOrder,
            [.. report.ReplacedServices.Select(static r => new DiagnosticsReplacementResponse(r.ServiceType, r.PluginId, r.Declared))],
            report.Warnings,
            [.. report.Migrations.Select(static m => new DiagnosticsMigrationResponse(m.PluginId, m.Elapsed.TotalMilliseconds))],
            snapshot.RetiredAlive);
    }

    private static DiagnosticsHooksResponse DescribeHooks(ShellHost shells)
    {
        var hooks = shells.Current.Hooks;
        var statistics = hooks.Statistics().ToDictionary(static s => s.HandlerId, StringComparer.Ordinal);
        var handlers = hooks.Handlers
            .OrderBy(static h => h.Hook.ToString(), StringComparer.Ordinal)
            .ThenBy(static h => h.Priority)
            .ThenBy(static h => h.Id, StringComparer.Ordinal)
            .Select(h => Describe(h, statistics.GetValueOrDefault(h.Id)))
            .ToList();
        return new DiagnosticsHooksResponse(hooks.CollectsStatistics, handlers, hooks.Warnings);
    }

    private static DiagnosticsHookResponse Describe(HookHandlerInfo info, HookHandlerStatistics? statistics)
    {
        var calls = statistics?.Calls ?? 0;
        var total = statistics?.TotalTime.TotalMilliseconds ?? 0;
        return new DiagnosticsHookResponse(
            info.Id,
            info.Hook.ToString(),
            info.PluginId,
            info.Kind.ToString(),
            info.Priority,
            info.Before,
            info.After,
            info.RemovedBy,
            calls,
            statistics?.Errors ?? 0,
            total,
            calls == 0 ? 0 : total / calls);
    }

    private static IReadOnlyList<DiagnosticsRegistryResponse> DescribeRegistries(ShellHost shells) =>
        [.. shells.Current.Registries.Entries
            .Select(static e => new DiagnosticsRegistryResponse(
                e.DeclaredType.FullName ?? e.DeclaredType.Name,
                e.Instance.GetType().FullName ?? e.Instance.GetType().Name,
                e.PluginId))
            .OrderBy(static e => e.PluginId, StringComparer.Ordinal)
            .ThenBy(static e => e.Type, StringComparer.Ordinal)];

    private static DiagnosticsLoaderResponse DescribeLoader(ShellHost shells, TimeProvider time)
    {
        var loader = shells.Diagnostics().Loader;
        return new DiagnosticsLoaderResponse(
            loader.Loaded,
            [.. loader.Unloaded.Select(static u => new DiagnosticsUnloadedResponse(u.Name, u.UnloadedAt, u.IsAlive))],
            loader.CountLeaked(time.GetUtcNow(), PluginLoader.LeakGracePeriod));
    }

    private static async Task<DiagnosticsPluginsResponse> DescribePluginsAsync(
        ShellHost shells,
        PluginCircuitBreaker breaker,
        IPluginUpdater updater,
        IPluginStateStore states,
        IPluginInstaller installer,
        IPluginCatalog catalog,
        CancellationToken cancellationToken)
    {
        var all = await states.LoadAsync(cancellationToken);
        var suspended = all.Values
            .Where(static s => s.IsSuspended)
            .OrderBy(static s => s.Id, StringComparer.Ordinal)
            .Select(static s => new DiagnosticsSuspendedResponse(s.Id, s.Version.ToNormalizedString(), s.SuspendedReason, s.SuspendedAt))
            .ToList();
        return new DiagnosticsPluginsResponse(
            [.. shells.Current.Hooks.Faults.FaultedPlugins.OrderBy(static id => id, StringComparer.Ordinal)],
            suspended,
            breaker.Trips,
            [.. updater.Available.Select(DescribeUpdate)],
            [.. updater.Observations.Select(DescribeObservation)],
            [.. installer.Installed().Select(static p => new InstalledPluginResponse(p.Id, p.Version, p.Sha256, p.InstalledAt, p.Source, p.Signer, p.Fingerprint))],
            [.. catalog.Problems.Select(static p => new PluginProblemResponse(p.Path, p.Message))]);
    }

    /// <summary>可用更新 → 响应（插件端点与诊断端点共用）。</summary>
    /// <param name="update">可用更新。</param>
    /// <returns>响应。</returns>
    internal static PluginUpdateResponse DescribeUpdate(PluginUpdateInfo update) =>
        new(update.Id, update.Current.ToNormalizedString(), update.Latest.ToNormalizedString(), update.Source, update.CheckedAt);

    /// <summary>观察期 → 响应。</summary>
    /// <param name="observation">观察记录。</param>
    /// <returns>响应。</returns>
    internal static PluginObservationResponse DescribeObservation(PluginUpdateObservation observation) =>
        new(observation.Id, observation.From.ToNormalizedString(), observation.To.ToNormalizedString(), observation.Until);
}
