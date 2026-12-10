using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Shells;
using NetPress.Shells;

namespace NetPress.Kernel.Plugins;

/// <summary>给钩子之外的地方（任务、插件端点）上报插件错误，计入当前 Shell 的故障窗口，达到阈值同样熔断。</summary>
public interface IPluginFaultReporter
{
    /// <summary>记一次错误。</summary>
    /// <param name="pluginId">出错的插件。</param>
    /// <param name="exception">异常。</param>
    void Report(string pluginId, Exception exception);
}

/// <summary>
/// 熔断与自动暂停：当前 Shell 的钩子表在某个插件的错误达到阈值（<c>Shell:Hooks:FaultThreshold</c> / <c>FaultWindow</c>）时发出故障事件，
/// 这里据此把它（连同依赖它的插件）从站点描述里拿掉并重建 Shell（<c>Plugins:AutoSuspend</c>，默认开），激活状态记下暂停原因；
/// 若它正处在更新后的观察期，则改为回滚到上一版本。内置模块不熔断（只告警）。管理员 <see cref="ResumeAsync"/> 恢复。
/// </summary>
public sealed class PluginCircuitBreaker : IHostedService, IPluginFaultReporter, IDisposable
{
    private readonly ShellHost _shells;
    private readonly IPluginCatalog _catalog;
    private readonly IPluginStateStore _states;
    private readonly IPluginUpdater _updater;
    private readonly IOptions<PluginOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<PluginCircuitBreaker> _logger;
    private readonly IShellDescriptorStore? _descriptors;
    private readonly SiteMutationLock? _mutationLock;
    private readonly IEnumerable<IPackageSynchronizer>? _synchronizers;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly List<Task> _pending = [];
    private ShellContext? _attached;

    private int _trips;
    private int _disposed;
    private bool _stopped;

    /// <summary>创建插件熔断器（兼容既有构造函数签名）。</summary>
    public PluginCircuitBreaker(
        ShellHost shells,
        IPluginCatalog catalog,
        IPluginStateStore states,
        IPluginUpdater updater,
        IOptions<PluginOptions> options,
        TimeProvider time,
        ILogger<PluginCircuitBreaker> logger,
        IShellDescriptorStore? descriptors = null)
        : this(shells, catalog, states, updater, options, time, logger, descriptors, mutationLock: null, synchronizers: null)
    {
    }

    /// <summary>创建插件熔断器并注入宿主单站点写锁与包同步器。</summary>
    [ActivatorUtilitiesConstructor]
    public PluginCircuitBreaker(
        ShellHost shells,
        IPluginCatalog catalog,
        IPluginStateStore states,
        IPluginUpdater updater,
        IOptions<PluginOptions> options,
        TimeProvider time,
        ILogger<PluginCircuitBreaker> logger,
        IShellDescriptorStore? descriptors,
        SiteMutationLock? mutationLock,
        IEnumerable<IPackageSynchronizer>? synchronizers = null)
    {
        ArgumentNullException.ThrowIfNull(shells);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(updater);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _shells = shells;
        _catalog = catalog;
        _states = states;
        _updater = updater;
        _options = options;
        _time = time;
        _logger = logger;
        _descriptors = descriptors;
        _mutationLock = mutationLock;
        _synchronizers = synchronizers;
    }

    /// <summary>熔断的次数（诊断用）。</summary>
    public int Trips => Volatile.Read(ref _trips);

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _shells.Changed += OnShellChanged;
        if (_shells.IsReady)
        {
            Attach(_shells.Current);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
            _stopped = true;
        _shells.Changed -= OnShellChanged;
        Attach(null);
        await _shutdown.CancelAsync();
        Task[] pending;
        lock (_lock)
            pending = [.. _pending];
        await Task.WhenAll(pending).WaitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public void Report(string pluginId, Exception exception)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(exception);
        if (!_shells.IsReady)
        {
            return;
        }

        Report(_shells.Current.Hooks.Faults, pluginId, exception);
    }

    /// <summary>向指定 Shell 的故障窗口记一次错误；若该 Shell 已退役则只记录日志，不污染当前 Shell 或触发熔断。</summary>
    internal void Report(Hooks.PluginFaultTracker faults, string pluginId, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(faults);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(exception);
        PluginLog.PluginFaultReported(_logger, pluginId, exception);
        var tripped = faults.Record(pluginId);
        if (!tripped || !_shells.IsReady)
        {
            return;
        }

        var shell = _shells.Current;
        if (!ReferenceEquals(shell.Hooks.Faults, faults))
        {
            return;
        }

        bool attached;
        lock (_lock)
        {
            attached = ReferenceEquals(_attached, shell);
        }

        if (!attached)
        {
            // 没挂上这个 Shell 的事件（熔断器还没启动）才自己兜底触发；挂上了的话 Record 已经发过事件
            OnFaulted(faults, new Hooks.PluginFaultedEventArgs(pluginId, 0));
        }
    }

    /// <summary>手动熔断一个插件（诊断页的「停用并标记」）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="reason">原因。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果：成功的 Code 是 <c>suspended</c>（观察期内改为回滚则是 <c>rolled-back</c>）；失败的 Code 有 <c>not-ready</c>、<c>not-enabled</c>、<c>built-in</c>、<c>auto-suspend-disabled</c>、<c>build-failed</c>、<c>conflict</c>。</returns>
    public Task<PluginUpdateResult> SuspendAsync(string pluginId, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return TripAsync(pluginId, reason, cancellationToken);
    }

    /// <summary>恢复被熔断的插件：加回站点描述并重建 Shell，成功后清掉暂停标记。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果；没有暂停记录或构建失败为失败。</returns>
    public async Task<PluginUpdateResult> ResumeAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        var state = (await _states.LoadAsync(cancellationToken)).GetValueOrDefault(pluginId);
        if (state?.SuspendedAt is null)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 没有被熔断", Code: "not-suspended");
        }

        if (!_shells.IsReady)
        {
            return new PluginUpdateResult(false, "站点还没就绪", Code: "not-ready");
        }

        return await ExecuteMutationAsync("plugin-resume", async (lease, ct) =>
        {
            await _gate.WaitAsync(ct);
            try
            {
                if (!_shells.IsReady)
                {
                    return new PluginUpdateResult(false, "站点还没就绪", Code: "not-ready");
                }

                var removed = false;
                if (lease is not null && _synchronizers is not null)
                {
                    foreach (var sync in _synchronizers.OfType<IPluginInstaller>())
                    {
                        if (sync is not ILockedPackageSynchronizer locked)
                        {
                            continue;
                        }

                        var syncResult = await locked.SyncLockedAsync(lease, [pluginId], ct);
                        if (!syncResult.Succeeded)
                        {
                            return new PluginUpdateResult(false, syncResult.StoreError ?? $"同步插件 {pluginId} 失败", state.Version, Code: "conflict");
                        }

                        if (syncResult.RemovedIds.Contains(pluginId))
                        {
                            removed = true;
                        }
                    }
                }

                await _catalog.RefreshAsync(ct);

                var fallback = _shells.Current.IsSafeMode ? _shells.SafeMode?.Requested ?? _shells.Current.Descriptor : _shells.Current.Descriptor;
                var descriptor = (_descriptors is null ? null : await _descriptors.LoadAsync(ct)) ?? fallback;
                if (descriptor.Plugins.Any(p => p.Id == pluginId))
                {
                    await _states.ClearSuspensionAsync(pluginId, ct);
                    return new PluginUpdateResult(true, "已经在站点描述里，只清掉了暂停标记", state.Version, state.Version, "resumed");
                }

                var installed = removed
                    ? [.. _catalog.Find(pluginId).Where(static d => d.Origin != PluginOrigin.Installed)]
                    : _catalog.Find(pluginId);
                var version = installed.FirstOrDefault(d => d.Version == state.Version)?.Version ?? (installed.Count > 0 ? installed[0].Version : null);
                if (version is null)
                {
                    return new PluginUpdateResult(false, $"插件 {pluginId} 没有安装，没法恢复", Code: "not-installed");
                }

                var next = descriptor with { Version = descriptor.Version + 1, Plugins = [.. descriptor.Plugins, new PluginRef(pluginId, version)] };
                var result = await ShellSwitch.ApplyAsync(_shells, _descriptors, next, ct);
                if (!result.Succeeded)
                {
                    return new PluginUpdateResult(false, $"恢复 {pluginId} 时 Shell 变更失败（步骤 {result.Step ?? result.Kind.ToString()}，插件 {result.PluginId ?? "-"}）：{result.Message}", state.Version, version,
                        result.Kind == ShellChangeKind.Conflict ? "conflict" : "build-failed");
                }

                // 成功激活的生命周期记录会清除暂停标记；失败时原记录保持不动。
                _shells.Current.Hooks.Faults.Reset(pluginId);

                PluginLog.PluginResumed(_logger, pluginId);
                return new PluginUpdateResult(true, null, state.Version, version, "resumed");
            }
            finally
            {
                _gate.Release();
            }
        }, cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        lock (_lock)
            _stopped = true;
        _shells.Changed -= OnShellChanged;
        Attach(null);
        _shutdown.Cancel();
        lock (_lock)
        {
            if (_pending.All(static task => task.IsCompleted))
            {
                _shutdown.Dispose();
                _gate.Dispose();
            }
        }
    }

    private void OnShellChanged(object? sender, ShellChangedEventArgs e) => Attach(e.Shell);

    private void Attach(ShellContext? shell)
    {
        lock (_lock)
        {
            if (ReferenceEquals(_attached, shell))
            {
                return;
            }

            _attached?.Hooks.Faults.Faulted -= OnFaulted;
            _attached = shell;
            shell?.Hooks.Faults.Faulted += OnFaulted;
        }
        if (shell is not null)
        {
            // BackgroundService 可能在 Changed 通知前已经失败。
            foreach (var plugin in shell.Hooks.Faults.FaultedPlugins)
                OnFaulted(shell.Hooks.Faults, new Hooks.PluginFaultedEventArgs(plugin, 0));
        }
    }

    private void OnFaulted(object? sender, Hooks.PluginFaultedEventArgs e)
    {
        var reason = e.ErrorsInWindow > 0 ? $"故障窗口内出错 {e.ErrorsInWindow} 次，达到阈值" : "上报的错误达到阈值";
        lock (_lock)
        {
            var origin = _shells.IsReady ? _shells.Current : null;
            if (_stopped || _shutdown.IsCancellationRequested || origin is null ||
                !ReferenceEquals(sender, origin.Hooks.Faults) || !_inFlight.Add(e.PluginId))
            {
                return;   // 已经在处理这个插件的熔断
            }

            // 创建与登记同锁，StopAsync 的快照不会漏掉已接受但尚未登记的动作；切断执行上下文防止继承外层回调重入守卫。
            var stopping = _shutdown.Token;
            var pending = SiteMutationLock.RunDetached(async () =>
            {
                try
                {
                    for (var attempt = 0; attempt < 3 && !stopping.IsCancellationRequested; attempt++)
                    {
                        if (!_shells.IsReady || !ReferenceEquals(_shells.Current, origin))
                            return;
                        try
                        {
                            var result = await TripAsync(e.PluginId, reason, stopping, origin);
                            if (result.Succeeded || result.Code is not ("build-failed" or "conflict" or "not-ready"))
                                return;
                        }
                        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { return; }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            PluginLog.SuspendFailed(_logger, e.PluginId, ex);
                        }
                        if (attempt < 2)
                            await Task.Delay(TimeSpan.FromSeconds(1 << attempt), _time, stopping);
                    }
                }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                {
                    // 正常停止只取消尚未提交的自动动作。
                }
                finally
                {
                    lock (_lock)
                    {
                        _inFlight.Remove(e.PluginId);
                    }
                }
            });
            _pending.RemoveAll(static task => task.IsCompleted);
            _pending.Add(pending);
        }
    }

    private async Task<PluginUpdateResult> TripAsync(string pluginId, string reason, CancellationToken cancellationToken, ShellContext? expectedShell = null)
    {
        if (!_shells.IsReady)
        {
            return new PluginUpdateResult(false, "站点还没就绪", Code: "not-ready");
        }

        var shell = _shells.Current;
        if (expectedShell is not null && !ReferenceEquals(shell, expectedShell))
        {
            return new PluginUpdateResult(false, "故障所属 Shell 已被替换，忽略旧故障动作", Code: "superseded");
        }
        var plugin = shell.Plugins.FirstOrDefault(p => p.Context.Id == pluginId);
        if (plugin is null)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 不在当前 Shell 里", Code: "not-enabled");   // 已经不在当前 Shell 里了
        }

        if (plugin.Context.IsBuiltIn)
        {
            PluginLog.BuiltInFaulted(_logger, pluginId, reason);
            return new PluginUpdateResult(false, $"{pluginId} 是内置模块，不自动停用（原因：{reason}）", plugin.Context.Version, Code: "built-in");
        }

        if (!_options.Value.AutoSuspend)
        {
            PluginLog.AutoSuspendDisabled(_logger, pluginId, reason);
            return new PluginUpdateResult(false, $"自动暂停已关闭（Plugins:AutoSuspend=false），{pluginId} 只记告警（原因：{reason}）", plugin.Context.Version, Code: "auto-suspend-disabled");
        }

        // 更新后的观察期内（从持久化状态读取权威观察记录，跨重启与双节点一致）：回滚并抑制坏版本而不是停用
        if (await _updater.FindObservationAsync(pluginId, cancellationToken) is { } observation && (expectedShell is null || _updater is PluginUpdater))
        {
            PluginLog.RollingBackAfterFault(_logger, pluginId, observation.To, observation.From, reason);
            var rolled = expectedShell is null
                ? await _updater.RollbackAsync(pluginId, cancellationToken)
                : await ((PluginUpdater)_updater).RollbackAsync(pluginId, expectedShell, cancellationToken, suppressFaultyVersion: true);
            if (rolled.Code == "superseded")
                return rolled;
            if (rolled.Succeeded)
            {
                Interlocked.Increment(ref _trips);
                return rolled;
            }

            PluginLog.RollbackFailed(_logger, pluginId, rolled.Message ?? "未知原因");
        }

        var result = await ExecuteMutationAsync("plugin-suspend", async (_, ct) =>
        {
            await _gate.WaitAsync(ct);
            try
            {
                // 排队期间可能已被其他动作换代，旧 Shell 的故障不能停用新 Shell。
                var currentShell = _shells.Current;
                if (expectedShell is not null && !ReferenceEquals(currentShell, expectedShell))
                {
                    return new PluginUpdateResult(false, "故障所属 Shell 已被替换，忽略旧故障动作", Code: "superseded");
                }
                var descriptor = currentShell.Descriptor;
                if (!descriptor.Plugins.Any(p => p.Id == pluginId))
                {
                    return new PluginUpdateResult(false, $"插件 {pluginId} 已不在站点描述里", Code: "not-enabled");
                }

                await _catalog.RefreshAsync(ct);
                if (expectedShell is not null && !ReferenceEquals(_shells.Current, expectedShell))
                {
                    return new PluginUpdateResult(false, "故障所属 Shell 已被替换，忽略旧故障动作", Code: "superseded");
                }
                var dependents = PluginDependents.Of(_catalog, descriptor, pluginId);
                var removed = new HashSet<string>(dependents, StringComparer.Ordinal) { pluginId };
                var now = _time.GetUtcNow();
                var next = descriptor with { Version = descriptor.Version + 1, Plugins = [.. descriptor.Plugins.Where(p => !removed.Contains(p.Id))] };
                var switchResult = await ShellSwitch.ApplyAsync(_shells, _descriptors, next, ct);
                if (!switchResult.Succeeded)
                {
                    PluginLog.SuspendBuildFailed(_logger, pluginId, switchResult.Step ?? switchResult.Kind.ToString(), switchResult.Message ?? "");
                    return new PluginUpdateResult(false, $"停用 {pluginId} 时 Shell 变更失败（步骤 {switchResult.Step ?? switchResult.Kind.ToString()}，插件 {switchResult.PluginId ?? "-"}）：{switchResult.Message}", plugin.Context.Version,
                        Code: switchResult.Kind == ShellChangeKind.Conflict ? "conflict" : "build-failed");
                }

                Interlocked.Increment(ref _trips);
                // 变更已提交：只补偿暂停记录，不重复停用。条件写入防止覆盖再次启用的状态。
                if (!await RecordSuspensionAsync(removed, pluginId, reason, now))
                {
                    const string message = "插件已停用，但暂停记录未保存；需要恢复时请通过插件页的启用入口或 plugin enable 重新启用。";
                    PluginLog.SuspensionIncomplete(_logger, pluginId, message);
                    return new PluginUpdateResult(false, message, plugin.Context.Version, Code: "suspended-state-failed");
                }
                PluginLog.PluginSuspended(_logger, pluginId, reason, dependents.Count);
                return new PluginUpdateResult(true, dependents.Count > 0 ? $"连带停用：{string.Join("、", dependents)}" : null, plugin.Context.Version, Code: "suspended");
            }
            finally
            {
                _gate.Release();
            }
        }, cancellationToken);

        return result;
    }

    private Task<T> ExecuteMutationAsync<T>(string operation, Func<SiteMutationLease?, CancellationToken, Task<T>> action, CancellationToken cancellationToken) =>
        _mutationLock is null
            ? action(null, cancellationToken)
            : _mutationLock.ExecuteAsync(operation, (lease, ct) => action(lease, ct), cancellationToken);

    private async Task<bool> RecordSuspensionAsync(HashSet<string> removed, string pluginId, string reason, DateTimeOffset at)
    {
        var remaining = new HashSet<string>(removed, StringComparer.Ordinal);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var all = await _states.LoadAsync(CancellationToken.None);
                foreach (var id in remaining.ToArray())
                {
                    if (_shells.IsReady && _shells.Current.Descriptor.Plugins.Any(p => p.Id == id))
                    {
                        remaining.Remove(id); // 管理员已经重新启用，旧故障不能覆盖新状态。
                        continue;
                    }
                    if (all.TryGetValue(id, out var state) && !state.IsActive &&
                        await _states.TrySuspendAsync(state, at, id == pluginId ? reason : $"依赖的插件 {pluginId} 被熔断", CancellationToken.None))
                    {
                        remaining.Remove(id);
                    }
                }
                if (remaining.Count == 0)
                    return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PluginLog.SuspendFailed(_logger, pluginId, ex);
            }
            if (attempt < 2)
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), _time);
        }
        return false;
    }
}
