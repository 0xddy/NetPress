using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
public sealed class PluginCircuitBreaker(ShellHost shells, IPluginCatalog catalog, IPluginStateStore states, IPluginUpdater updater, IOptions<PluginOptions> options, TimeProvider time, ILogger<PluginCircuitBreaker> logger, IShellDescriptorStore? descriptors = null) : IHostedService, IPluginFaultReporter, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly List<Task> _pending = [];
    private ShellContext? _attached;

    private int _trips;
    private int _disposed;
    private bool _stopped;

    /// <summary>熔断的次数（诊断用）。</summary>
    public int Trips => Volatile.Read(ref _trips);

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        shells.Changed += OnShellChanged;
        if (shells.IsReady)
        {
            Attach(shells.Current);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
            _stopped = true;
        shells.Changed -= OnShellChanged;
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
        if (!shells.IsReady)
        {
            return;
        }

        Report(shells.Current.Hooks.Faults, pluginId, exception);
    }

    /// <summary>向指定 Shell 的故障窗口记一次错误；若该 Shell 已退役则只记录日志，不污染当前 Shell 或触发熔断。</summary>
    internal void Report(Hooks.PluginFaultTracker faults, string pluginId, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(faults);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(exception);
        PluginLog.PluginFaultReported(logger, pluginId, exception);
        var tripped = faults.Record(pluginId);
        if (!tripped || !shells.IsReady)
        {
            return;
        }

        var shell = shells.Current;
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
        var state = (await states.LoadAsync(cancellationToken)).GetValueOrDefault(pluginId);
        if (state?.SuspendedAt is null)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 没有被熔断", Code: "not-suspended");
        }

        if (!shells.IsReady)
        {
            return new PluginUpdateResult(false, "站点还没就绪", Code: "not-ready");
        }

        await catalog.RefreshAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!shells.IsReady)
            {
                return new PluginUpdateResult(false, "站点还没就绪", Code: "not-ready");
            }

            var descriptor = shells.Current.Descriptor;
            if (descriptor.Plugins.Any(p => p.Id == pluginId))
            {
                await states.ClearSuspensionAsync(pluginId, cancellationToken);
                return new PluginUpdateResult(true, "已经在站点描述里，只清掉了暂停标记", state.Version, state.Version, "resumed");
            }

            var installed = catalog.Find(pluginId);
            var version = installed.FirstOrDefault(d => d.Version == state.Version)?.Version ?? (installed.Count > 0 ? installed[0].Version : null);
            if (version is null)
            {
                return new PluginUpdateResult(false, $"插件 {pluginId} 没有安装，没法恢复", Code: "not-installed");
            }

            var next = descriptor with { Version = descriptor.Version + 1, Plugins = [.. descriptor.Plugins, new PluginRef(pluginId, version)] };
            var result = await ShellSwitch.ApplyAsync(shells, descriptors, next, cancellationToken);
            if (!result.Succeeded)
            {
                return new PluginUpdateResult(false, $"恢复 {pluginId} 时 Shell 变更失败（步骤 {result.Step ?? result.Kind.ToString()}，插件 {result.PluginId ?? "-"}）：{result.Message}", state.Version, version,
                    result.Kind == ShellChangeKind.Conflict ? "conflict" : "build-failed");
            }

            // 成功激活的生命周期记录会清除暂停标记；失败时原记录保持不动。
            shells.Current.Hooks.Faults.Reset(pluginId);

            PluginLog.PluginResumed(logger, pluginId);
            return new PluginUpdateResult(true, null, state.Version, version, "resumed");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        lock (_lock)
            _stopped = true;
        shells.Changed -= OnShellChanged;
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
            var origin = shells.IsReady ? shells.Current : null;
            if (_stopped || _shutdown.IsCancellationRequested || origin is null ||
                !ReferenceEquals(sender, origin.Hooks.Faults) || !_inFlight.Add(e.PluginId))
            {
                return;   // 已经在处理这个插件的熔断
            }

            // 创建与登记同锁，StopAsync 的快照不会漏掉已接受但尚未登记的动作。
            var stopping = _shutdown.Token;
            var pending = Task.Run(async () =>
            {
                try
                {
                    for (var attempt = 0; attempt < 3 && !stopping.IsCancellationRequested; attempt++)
                    {
                        if (!shells.IsReady || !ReferenceEquals(shells.Current, origin))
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
                            PluginLog.SuspendFailed(logger, e.PluginId, ex);
                        }
                        if (attempt < 2)
                            await Task.Delay(TimeSpan.FromSeconds(1 << attempt), time, stopping);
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
        if (!shells.IsReady)
        {
            return new PluginUpdateResult(false, "站点还没就绪", Code: "not-ready");
        }

        var shell = shells.Current;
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
            PluginLog.BuiltInFaulted(logger, pluginId, reason);
            return new PluginUpdateResult(false, $"{pluginId} 是内置模块，不自动停用（原因：{reason}）", plugin.Context.Version, Code: "built-in");
        }

        if (!options.Value.AutoSuspend)
        {
            PluginLog.AutoSuspendDisabled(logger, pluginId, reason);
            return new PluginUpdateResult(false, $"自动暂停已关闭（Plugins:AutoSuspend=false），{pluginId} 只记告警（原因：{reason}）", plugin.Context.Version, Code: "auto-suspend-disabled");
        }

        // 更新后的观察期内（从持久化状态读取权威观察记录，跨重启与双节点一致）：回滚并抑制坏版本而不是停用
        if (await updater.FindObservationAsync(pluginId, cancellationToken) is { } observation && (expectedShell is null || updater is PluginUpdater))
        {
            PluginLog.RollingBackAfterFault(logger, pluginId, observation.To, observation.From, reason);
            var rolled = expectedShell is null
                ? await updater.RollbackAsync(pluginId, cancellationToken)
                : await ((PluginUpdater)updater).RollbackAsync(pluginId, expectedShell, cancellationToken, suppressFaultyVersion: true);
            if (rolled.Code == "superseded")
                return rolled;
            if (rolled.Succeeded)
            {
                Interlocked.Increment(ref _trips);
                return rolled;
            }

            PluginLog.RollbackFailed(logger, pluginId, rolled.Message ?? "未知原因");
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            // 排队期间可能已被其他动作换代，旧 Shell 的故障不能停用新 Shell。
            var currentShell = shells.Current;
            if (expectedShell is not null && !ReferenceEquals(currentShell, expectedShell))
            {
                return new PluginUpdateResult(false, "故障所属 Shell 已被替换，忽略旧故障动作", Code: "superseded");
            }
            var descriptor = currentShell.Descriptor;
            if (!descriptor.Plugins.Any(p => p.Id == pluginId))
            {
                return new PluginUpdateResult(false, $"插件 {pluginId} 已不在站点描述里", Code: "not-enabled");
            }

            await catalog.RefreshAsync(cancellationToken);
            if (expectedShell is not null && !ReferenceEquals(shells.Current, expectedShell))
            {
                return new PluginUpdateResult(false, "故障所属 Shell 已被替换，忽略旧故障动作", Code: "superseded");
            }
            var dependents = PluginDependents.Of(catalog, descriptor, pluginId);
            var removed = new HashSet<string>(dependents, StringComparer.Ordinal) { pluginId };
            var now = time.GetUtcNow();
            var next = descriptor with { Version = descriptor.Version + 1, Plugins = [.. descriptor.Plugins.Where(p => !removed.Contains(p.Id))] };
            var result = await ShellSwitch.ApplyAsync(shells, descriptors, next, cancellationToken);
            if (!result.Succeeded)
            {
                PluginLog.SuspendBuildFailed(logger, pluginId, result.Step ?? result.Kind.ToString(), result.Message ?? "");
                return new PluginUpdateResult(false, $"停用 {pluginId} 时 Shell 变更失败（步骤 {result.Step ?? result.Kind.ToString()}，插件 {result.PluginId ?? "-"}）：{result.Message}", plugin.Context.Version,
                    Code: result.Kind == ShellChangeKind.Conflict ? "conflict" : "build-failed");
            }

            Interlocked.Increment(ref _trips);
            // 变更已提交：只补偿暂停记录，不重复停用。条件写入防止覆盖再次启用的状态。
            if (!await RecordSuspensionAsync(removed, pluginId, reason, now))
            {
                const string message = "插件已停用，但暂停记录未保存；需要恢复时请通过插件页的启用入口或 plugin enable 重新启用。";
                PluginLog.SuspensionIncomplete(logger, pluginId, message);
                return new PluginUpdateResult(false, message, plugin.Context.Version, Code: "suspended-state-failed");
            }
            PluginLog.PluginSuspended(logger, pluginId, reason, dependents.Count);
            return new PluginUpdateResult(true, dependents.Count > 0 ? $"连带停用：{string.Join("、", dependents)}" : null, plugin.Context.Version, Code: "suspended");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> RecordSuspensionAsync(HashSet<string> removed, string pluginId, string reason, DateTimeOffset at)
    {
        var remaining = new HashSet<string>(removed, StringComparer.Ordinal);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var all = await states.LoadAsync(CancellationToken.None);
                foreach (var id in remaining.ToArray())
                {
                    if (shells.IsReady && shells.Current.Descriptor.Plugins.Any(p => p.Id == id))
                    {
                        remaining.Remove(id); // 管理员已经重新启用，旧故障不能覆盖新状态。
                        continue;
                    }
                    if (all.TryGetValue(id, out var state) && !state.IsActive &&
                        await states.TrySuspendAsync(state, at, id == pluginId ? reason : $"依赖的插件 {pluginId} 被熔断", CancellationToken.None))
                    {
                        remaining.Remove(id);
                    }
                }
                if (remaining.Count == 0)
                    return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PluginLog.SuspendFailed(logger, pluginId, ex);
            }
            if (attempt < 2)
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), time);
        }
        return false;
    }
}
