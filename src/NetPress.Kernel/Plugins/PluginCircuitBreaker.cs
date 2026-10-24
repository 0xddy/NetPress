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
    private ShellContext? _attached;

    private int _trips;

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
    public Task StopAsync(CancellationToken cancellationToken)
    {
        shells.Changed -= OnShellChanged;
        Attach(null);
        return Task.CompletedTask;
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

        var shell = shells.Current;
        PluginLog.PluginFaultReported(logger, pluginId, exception);
        var tripped = shell.Hooks.Faults.Record(pluginId);
        bool attached;
        lock (_lock)
        {
            attached = ReferenceEquals(_attached, shell);
        }

        if (tripped && !attached)
        {
            // 没挂上这个 Shell 的事件（熔断器还没启动）才自己兜底触发；挂上了的话 Record 已经发过事件
            OnFaulted(shell.Hooks.Faults, new Hooks.PluginFaultedEventArgs(pluginId, 0));
        }
    }

    /// <summary>手动熔断一个插件（诊断页的「停用并标记」）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="reason">原因。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果：成功的 Code 是 <c>suspended</c>（观察期内改为回滚则是 <c>rolled-back</c>）；失败的 Code 有 <c>not-ready</c>、<c>not-enabled</c>、<c>built-in</c>、<c>auto-suspend-disabled</c>、<c>build-failed</c>。</returns>
    public Task<PluginUpdateResult> SuspendAsync(string pluginId, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return TripAsync(pluginId, reason, cancellationToken);
    }

    /// <summary>恢复被熔断的插件：清掉暂停标记，加回站点描述并重建 Shell。</summary>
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
        var descriptor = shells.Current.Descriptor;
        if (descriptor.Plugins.Any(p => p.Id == pluginId))
        {
            await states.SaveAsync(state with { SuspendedAt = null, SuspendedReason = null }, cancellationToken);
            return new PluginUpdateResult(true, "已经在站点描述里，只清掉了暂停标记", state.Version, state.Version, "resumed");
        }

        var installed = catalog.Find(pluginId);
        var version = installed.FirstOrDefault(d => d.Version == state.Version)?.Version ?? (installed.Count > 0 ? installed[0].Version : null);
        if (version is null)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 没有安装，没法恢复", Code: "not-installed");
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await states.SaveAsync(state with { SuspendedAt = null, SuspendedReason = null }, cancellationToken);
            var next = descriptor with { Version = descriptor.Version + 1, Plugins = [.. descriptor.Plugins, new PluginRef(pluginId, version)] };
            var result = await shells.ReloadAsync(next, cancellationToken);
            if (!result.Succeeded)
            {
                var error = result.Error!;
                await states.SaveAsync(state, cancellationToken);   // 恢复失败：暂停标记留着
                return new PluginUpdateResult(false, $"恢复 {pluginId} 时 Shell 构建失败（步骤 {error.Step}，插件 {error.PluginId ?? "-"}）：{error.Message}", state.Version, version, "build-failed");
            }

            shells.Current.Hooks.Faults.Reset(pluginId);
            if (descriptors is not null)
            {
                await descriptors.SaveAsync(next, CancellationToken.None);
            }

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
        shells.Changed -= OnShellChanged;
        Attach(null);
        _gate.Dispose();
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
    }

    private void OnFaulted(object? sender, Hooks.PluginFaultedEventArgs e)
    {
        var reason = e.ErrorsInWindow > 0 ? $"故障窗口内出错 {e.ErrorsInWindow} 次，达到阈值" : "上报的错误达到阈值";
        lock (_lock)
        {
            if (!_inFlight.Add(e.PluginId))
            {
                return;   // 已经在处理这个插件的熔断
            }
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await TripAsync(e.PluginId, reason, CancellationToken.None);
            }
            catch (Exception ex)
            {
                PluginLog.SuspendFailed(logger, e.PluginId, ex);
            }
            finally
            {
                lock (_lock)
                {
                    _inFlight.Remove(e.PluginId);
                }
            }
        });
    }

    private async Task<PluginUpdateResult> TripAsync(string pluginId, string reason, CancellationToken cancellationToken)
    {
        if (!shells.IsReady)
        {
            return new PluginUpdateResult(false, "站点还没就绪", Code: "not-ready");
        }

        var shell = shells.Current;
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

        // 更新后的观察期内：回滚而不是停用
        if (updater.FindObservation(pluginId) is { } observation)
        {
            PluginLog.RollingBackAfterFault(logger, pluginId, observation.To, observation.From, reason);
            var rolled = await updater.RollbackAsync(pluginId, cancellationToken);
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
            var descriptor = shells.Current.Descriptor;
            if (!descriptor.Plugins.Any(p => p.Id == pluginId))
            {
                return new PluginUpdateResult(false, $"插件 {pluginId} 已不在站点描述里", Code: "not-enabled");
            }

            await catalog.RefreshAsync(cancellationToken);
            var dependents = PluginDependents.Of(catalog, descriptor, pluginId);
            var removed = new HashSet<string>(dependents, StringComparer.Ordinal) { pluginId };
            var now = time.GetUtcNow();
            var all = await states.LoadAsync(cancellationToken);
            foreach (var id in removed)
            {
                var version = descriptor.Plugins.First(p => p.Id == id).Version;
                var state = all.GetValueOrDefault(id) ?? new PluginState(id, version, now, now, true);
                var why = id == pluginId ? reason : $"依赖的插件 {pluginId} 被熔断";
                await states.SaveAsync(state with { SuspendedAt = now, SuspendedReason = why }, cancellationToken);
            }

            var next = descriptor with { Version = descriptor.Version + 1, Plugins = [.. descriptor.Plugins.Where(p => !removed.Contains(p.Id))] };
            var result = await shells.ReloadAsync(next, cancellationToken);
            if (!result.Succeeded)
            {
                foreach (var id in removed)
                {
                    if (all.TryGetValue(id, out var state))
                    {
                        await states.SaveAsync(state, cancellationToken);
                    }
                    else
                    {
                        await states.RemoveAsync(id, cancellationToken);
                    }
                }

                var error = result.Error!;
                PluginLog.SuspendBuildFailed(logger, pluginId, error.Step.ToString(), error.Message);
                return new PluginUpdateResult(false, $"停用 {pluginId} 后 Shell 构建失败（步骤 {error.Step}，插件 {error.PluginId ?? "-"}）：{error.Message}；站点描述未改", plugin.Context.Version, Code: "build-failed");
            }

            if (descriptors is not null)
            {
                await descriptors.SaveAsync(next, CancellationToken.None);
            }

            Interlocked.Increment(ref _trips);
            PluginLog.PluginSuspended(logger, pluginId, reason, dependents.Count);
            return new PluginUpdateResult(true, dependents.Count > 0 ? $"连带停用：{string.Join("、", dependents)}" : null, plugin.Context.Version, Code: "suspended");
        }
        finally
        {
            _gate.Release();
        }
    }
}
