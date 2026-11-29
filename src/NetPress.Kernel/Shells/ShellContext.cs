using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Shells;

namespace NetPress.Kernel.Shells;

/// <summary>装进 Shell 的一个插件：身份、加载结果、入口实例。</summary>
/// <param name="Context">身份。</param>
/// <param name="Loaded">加载结果。</param>
/// <param name="Instance">入口实例。</param>
public sealed record ShellPlugin(PluginContext Context, LoadedPlugin Loaded, Plugin Instance);

/// <summary>Shell 下线各阶段的耗时。</summary>
/// <param name="StopServices">停后台服务。</param>
/// <param name="Drain">等进行中的请求归零。</param>
/// <param name="Dispose">释放容器与插件。</param>
/// <param name="ActiveAtRetire">标记下线那一刻还在进行中的请求数。</param>
/// <param name="StopTimedOut">停后台服务是否超时。</param>
/// <param name="DrainTimedOut">排空是否超时（超时后强制释放）。</param>
public sealed record ShellRetireReport(TimeSpan StopServices, TimeSpan Drain, TimeSpan Dispose, long ActiveAtRetire, bool StopTimedOut, bool DrainTimedOut);

/// <summary>
/// 站点运行时：DI 容器、冻结的钩子表、注册表、自己的请求管线、装进来的插件。整体重建、原子切换，
/// 插件启停不重启进程。进行中的请求计数与「已下线」标记放在同一个 <see cref="long"/> 里（高位标记 + 低位计数），
/// 进入与判断是否下线是一次原子操作，不存在「取到 Shell 之后、计数 +1 之前」被释放的窗口（阶段 0 原型 S2）。
/// </summary>
public sealed class ShellContext : IAsyncDisposable
{
    private const long RetiredFlag = 1L << 62;

    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly PluginLoader _loader;
    private readonly ILogger _logger;
    private readonly List<IHostedService> _started = [];
    private long _state;
    private int _disposed;
    private int _stopping;

    internal ShellContext(
        ShellDescriptor descriptor,
        ServiceProvider services,
        HookTable hooks,
        RegistrySet registries,
        RequestDelegate pipeline,
        IReadOnlyList<ShellPlugin> plugins,
        ShellBuildReport report,
        DateTimeOffset builtAt,
        PluginLoader loader,
        ILogger logger,
        NetPress.Caching.IFastPageCache? fastPageCache = null)
    {
        Descriptor = descriptor;
        Services = services;
        Hooks = hooks;
        Registries = registries;
        Pipeline = pipeline;
        Plugins = plugins;
        Report = report;
        BuiltAt = builtAt;
        _loader = loader;
        _logger = logger;
        FastPageCache = fastPageCache;
    }

    /// <summary>本 Shell 可选注册的入口级极速页面缓存，在创建请求作用域前执行。</summary>
    public NetPress.Caching.IFastPageCache? FastPageCache { get; }

    /// <summary>站点描述：插件已按依赖排序，版本是实际加载的版本。</summary>
    public ShellDescriptor Descriptor { get; }

    /// <summary>本 Shell 的 DI 容器。请求与后台任务从这里创建作用域。</summary>
    public IServiceProvider Services { get; }

    /// <summary>冻结后的钩子表。</summary>
    public HookTable Hooks { get; }

    /// <summary>冻结后的注册表。</summary>
    public RegistrySet Registries { get; }

    /// <summary>本 Shell 自己的请求管线。</summary>
    public RequestDelegate Pipeline { get; }

    /// <summary>按加载顺序排列的插件。</summary>
    public IReadOnlyList<ShellPlugin> Plugins { get; }

    /// <summary>构建报告。</summary>
    public ShellBuildReport Report { get; }

    /// <summary>构建完成时间。</summary>
    public DateTimeOffset BuiltAt { get; }

    /// <summary>是否安全模式（启动时正常描述构建失败，退回「仅内置模块 + 默认主题」）。</summary>
    public bool IsSafeMode { get; internal set; }

    /// <summary>是否已下线。</summary>
    public bool IsRetired => (Volatile.Read(ref _state) & RetiredFlag) != 0;

    /// <summary>进行中的请求数。</summary>
    public long ActiveRequests => Volatile.Read(ref _state) & ~RetiredFlag;

    /// <summary>进入 Shell：请求计数 +1。已下线则回退并返回 <see langword="false"/>，调用方应重取当前 Shell。</summary>
    /// <returns>是否成功进入。</returns>
    public bool TryEnter()
    {
        var state = Interlocked.Increment(ref _state);
        if ((state & RetiredFlag) == 0)
        {
            return true;
        }

        Exit();
        return false;
    }

    /// <summary>离开 Shell：请求计数 −1；已下线且归零时放行回收。</summary>
    public void Exit()
    {
        if (Interlocked.Decrement(ref _state) == RetiredFlag)
        {
            _drained.TrySetResult();
        }
    }

    /// <summary>从本 Shell 的容器创建作用域。</summary>
    /// <returns>异步作用域。</returns>
    public AsyncServiceScope CreateScope() => Services.CreateAsyncScope();

    /// <summary>为某个作用域创建钩子调度器。</summary>
    /// <param name="scopeServices">作用域的服务提供者。</param>
    /// <returns>调度器。</returns>
    public HookDispatcher CreateHooks(IServiceProvider scopeServices) => new(Hooks, scopeServices, Descriptor);

    /// <summary>成为当前 Shell 之后：启动属于本 Shell 的后台服务，触发 <see cref="ShellHooks.Activated"/>。失败只记日志，不影响切换。</summary>
    internal async Task ActivateAsync(TimeSpan startTimeout, TimeProvider time, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(startTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        foreach (var service in Services.GetServices<IHostedService>())
        {
            try
            {
                await service.StartAsync(linked.Token);
                _started.Add(service);
                if (service is BackgroundService { ExecuteTask: { } execution })
                {
                    _ = ObserveServiceAsync(service, execution);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                ShellLog.HostedServiceFailed(_logger, "启动", service.GetType().FullName ?? "", Descriptor.Version, ex);
            }
        }

        await DispatchAsync(ShellHooks.Activated, cancellationToken);
    }

    /// <summary>
    /// 下线：触发 <see cref="ShellHooks.Retiring"/> → 标记下线并通知本 Shell 的 <c>ApplicationStopping</c> → 停后台服务 → 等进行中的请求归零 → 通知 <c>ApplicationStopped</c> → 释放容器与插件（最后一个引用释放后卸载可回收上下文）。
    /// 排空与停服务各有超时，超时后记下数量并强制释放。
    /// </summary>
    internal async Task<ShellRetireReport> RetireAsync(TimeSpan stopTimeout, TimeSpan drainTimeout, TimeProvider time)
    {
        Volatile.Write(ref _stopping, 1);
        var started = Stopwatch.GetTimestamp();
        await DispatchAsync(ShellHooks.Retiring, CancellationToken.None);

        var state = Interlocked.Add(ref _state, RetiredFlag);
        var activeAtRetire = state & ~RetiredFlag;
        if (state == RetiredFlag)
        {
            _drained.TrySetResult();
        }

        var lifetime = Services.GetService<IHostApplicationLifetime>() as ShellBuilder.ShellApplicationLifetime;
        lifetime?.NotifyStopping();

        var stopTimedOut = false;
        using (var timeout = new CancellationTokenSource(stopTimeout, time))
        {
            for (var i = _started.Count - 1; i >= 0; i--)
            {
                try
                {
                    await _started[i].StopAsync(timeout.Token);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    stopTimedOut = true;
                    ShellLog.HostedServiceStopTimedOut(_logger, _started[i].GetType().FullName ?? "", Descriptor.Version);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ShellLog.HostedServiceFailed(_logger, "停止", _started[i].GetType().FullName ?? "", Descriptor.Version, ex);
                }
            }
        }

        var stopped = Stopwatch.GetElapsedTime(started);

        var drainTimedOut = false;
        try
        {
            await _drained.Task.WaitAsync(drainTimeout, time);
        }
        catch (TimeoutException)
        {
            drainTimedOut = true;
            ShellLog.DrainTimedOut(_logger, Descriptor.Version, ActiveRequests, drainTimeout);
        }

        var drained = Stopwatch.GetElapsedTime(started);
        lifetime?.NotifyStopped();
        await DisposeAsync();
        var disposed = Stopwatch.GetElapsedTime(started);

        var report = new ShellRetireReport(stopped, drained - stopped, disposed - drained, activeAtRetire, stopTimedOut, drainTimedOut);
        ShellLog.Retired(_logger, Descriptor.Version, activeAtRetire, report.StopServices.TotalMilliseconds, report.Drain.TotalMilliseconds, report.Dispose.TotalMilliseconds);
        return report;
    }

    /// <summary>释放容器与插件引用。下线流程会调用；没有成为过当前 Shell 的候选也要调用。</summary>
    /// <returns>完成任务。</returns>
    public async ValueTask DisposeAsync()
    {
        Volatile.Write(ref _stopping, 1);
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await ((ServiceProvider)Services).DisposeAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShellLog.DisposeFailed(_logger, Descriptor.Version, ex);
        }

        foreach (var plugin in Plugins)
        {
            _loader.Release(plugin.Loaded);
        }
    }

    private async Task ObserveServiceAsync(IHostedService service, Task execution)
    {
        try
        {
            await execution;
        }
        catch (OperationCanceledException) when (Volatile.Read(ref _stopping) != 0 && execution.IsCanceled)
        {
            // Shell 正常下线，不将停止令牌的取消计入插件故障。
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            var assembly = service.GetType().Assembly;
            var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(assembly);
            var plugin = Plugins.FirstOrDefault(p => p.Loaded.Assembly == assembly ||
                p.Loaded.Context is not null && ReferenceEquals(p.Loaded.Context, context));
            ShellLog.HostedServiceFaulted(_logger, service.GetType().FullName ?? "", Descriptor.Version, plugin?.Context.Id ?? "netpress", exception);
            if (plugin is not null && Volatile.Read(ref _stopping) == 0)
            {
                // 归属于创建服务的 Shell，不能将已下线服务的故障计入新的 Shell。
                Hooks.Faults.Record(plugin.Context.Id);
            }
        }
    }

    private async Task DispatchAsync(NetPress.Hooks.ActionHook<ShellLifecycleArgs> hook, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = CreateScope();
            await CreateHooks(scope.ServiceProvider).DoAsync(hook, new ShellLifecycleArgs(Descriptor), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // 异常策略为 Throw（开发）时处理器的异常会到这里；生命周期通知失败不影响切换
            ShellLog.LifecycleHookFailed(_logger, hook.Name, Descriptor.Version, ex);
        }
    }
}
