using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Plugins;
using NetPress.Shells;
using NuGet.Versioning;

namespace NetPress.Kernel.Plugins;

/// <summary>一个可用的更新：已启用的版本与插件源上最新的版本。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Current">现在启用的版本。</param>
/// <param name="Latest">源上最新的版本（与当前同为预发布才考虑预发布）。</param>
/// <param name="Source">提供最新版本的插件源名。</param>
/// <param name="CheckedAt">检查时间。</param>
public sealed record PluginUpdateInfo(string Id, SemanticVersion Current, SemanticVersion Latest, string Source, DateTimeOffset CheckedAt);

/// <summary>更新 / 回滚的结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="Message">失败原因或说明。</param>
/// <param name="From">切换前的版本。</param>
/// <param name="To">切换后的版本。</param>
/// <param name="Code">机器可读的结果码：<c>immutable</c>（不可变部署）、<c>not-ready</c>、<c>not-enabled</c>、<c>not-installed</c>、<c>install-failed</c>、<c>same-version</c>、<c>build-failed</c>、<c>conflict</c>（保存描述时别的节点刚改过，这次切换不算数）、<c>no-previous</c>、<c>not-suspended</c>、<c>built-in</c>、<c>auto-suspend-disabled</c>；成功为 <c>updated</c> / <c>rolled-back</c> / <c>resumed</c> / <c>suspended</c> / <c>unchanged</c>。</param>
public sealed record PluginUpdateResult(bool Succeeded, string? Message, SemanticVersion? From = null, SemanticVersion? To = null, string? Code = null);

/// <summary>更新后正在观察的插件：观察期内熔断就回滚。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="From">更新前的版本（回滚目标）。</param>
/// <param name="To">更新到的版本。</param>
/// <param name="Until">观察期截止。</param>
public sealed record PluginUpdateObservation(string Id, SemanticVersion From, SemanticVersion To, DateTimeOffset Until);

/// <summary>
/// 插件更新：检查插件源上的新版本、更新（装新包 → 切换站点描述 → 重建 Shell，失败则描述不动）、回滚到上一版本（旧包保留着）；
/// 更新后的观察期由 <see cref="PluginCircuitBreaker"/> 用——期内熔断自动回滚而不是停用。
/// </summary>
public interface IPluginUpdater
{
    /// <summary>上次检查到的可用更新。</summary>
    IReadOnlyList<PluginUpdateInfo> Available { get; }

    /// <summary>正在观察期内的更新。</summary>
    IReadOnlyList<PluginUpdateObservation> Observations { get; }

    /// <summary>对已启用的已安装插件查一遍插件源，刷新 <see cref="Available"/>。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可用更新。</returns>
    Task<IReadOnlyList<PluginUpdateInfo>> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>更新到 <paramref name="version"/>（空为源上最新）：先装包，再把站点描述切到新版本并重建 Shell；构建失败时描述不动、新包留在本地。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="version">目标版本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<PluginUpdateResult> UpdateAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default);

    /// <summary>回滚到激活状态里记的上一版本（必须还装着）。回滚不触发升级回调。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<PluginUpdateResult> RollbackAsync(string pluginId, CancellationToken cancellationToken = default);

    /// <summary>开关某个插件的自动更新（检查到新版本就更新）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="enabled">是否开启。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>插件有激活记录则为 <see langword="true"/>。</returns>
    Task<bool> SetAutoUpdateAsync(string pluginId, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>某个插件是否在更新后的观察期内。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <returns>观察记录或 <see langword="null"/>。</returns>
    PluginUpdateObservation? FindObservation(string pluginId);
}

/// <summary><see cref="IPluginUpdater"/> 的实现（宿主单例）。</summary>
public sealed class PluginUpdater(IPluginInstaller installer, IPluginCatalog catalog, ShellHost shells, IPluginStateStore states, IOptions<PluginOptions> options, TimeProvider time, ILogger<PluginUpdater> logger, IShellDescriptorStore? descriptors = null, IDistributedLock? packageLock = null) : IPluginUpdater, IDisposable
{
    private readonly ConcurrentDictionary<string, PluginUpdateInfo> _available = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PluginUpdateObservation> _observations = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _switching = new(1, 1);

    /// <inheritdoc />
    public IReadOnlyList<PluginUpdateInfo> Available
    {
        get
        {
            var current = VersionsInUse();
            return [.. _available.Values.Where(u => current.GetValueOrDefault(u.Id) == u.Current).OrderBy(static u => u.Id, StringComparer.Ordinal)];
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<PluginUpdateObservation> Observations
    {
        get
        {
            Expire();
            return [.. _observations.Values.OrderBy(static o => o.Id, StringComparer.Ordinal)];
        }
    }

    /// <inheritdoc />
    public PluginUpdateObservation? FindObservation(string pluginId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        Expire();
        return _observations.GetValueOrDefault(pluginId);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PluginUpdateInfo>> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!shells.IsReady)
        {
            return Available;
        }

        var now = time.GetUtcNow();
        var installed = installer.Installed().Select(static p => p.Id).ToHashSet(StringComparer.Ordinal);
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plugin in shells.Current.Descriptor.Plugins.Where(p => installed.Contains(p.Id)))
        {
            var versions = await installer.VersionsAsync(PackageIdOf(plugin.Id, plugin.Version), cancellationToken);
            var candidates = versions
                .Select(static v => (Info: v, Version: SemanticVersion.TryParse(v.Version, out var parsed) ? parsed : null))
                .Where(c => c.Version is not null && c.Version > plugin.Version && (plugin.Version.IsPrerelease || !c.Version.IsPrerelease))
                .OrderByDescending(static c => c.Version)
                .ToList();
            if (candidates.Count > 0)
            {
                var best = candidates[0];
                _available[plugin.Id] = new PluginUpdateInfo(plugin.Id, plugin.Version, best.Version!, best.Info.Source, now);
                found.Add(plugin.Id);
                PluginLog.UpdateAvailable(logger, plugin.Id, plugin.Version, best.Version!, best.Info.Source);
            }
        }

        foreach (var stale in _available.Keys.Where(k => !found.Contains(k)).ToList())
        {
            _available.TryRemove(stale, out _);
        }

        return Available;
    }

    /// <inheritdoc />
    public async Task<PluginUpdateResult> UpdateAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        if (!options.Value.AllowRuntimeInstall)
        {
            return new PluginUpdateResult(false, "不可变部署模式（Plugins:AllowRuntimeInstall=false）：不能更新插件，换镜像或程序目录升级", Code: "immutable");
        }

        if (!shells.IsReady)
        {
            return new PluginUpdateResult(false, "站点还没就绪", Code: "not-ready");
        }

        var current = shells.Current.Descriptor.Plugins.FirstOrDefault(p => p.Id == pluginId);
        if (current.Id is null)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 没有启用，直接安装想要的版本再启用即可", Code: "not-enabled");
        }

        // 包 ID 以已安装记录为准（SDK 打的包两者相同；手工打的可能不同）
        var install = await installer.InstallAsync(PackageIdOf(pluginId, current.Version), version, new PluginInstallOptions { KeepPreviousVersions = true }, cancellationToken);
        if (!install.Succeeded || install.Version is null)
        {
            return new PluginUpdateResult(false, install.Findings.Count > 0 ? install.Findings[^1].Message : $"没有装上 {pluginId} 的新版本", current.Version, Code: "install-failed");
        }

        if (install.Version == current.Version)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 已经是 {current.Version.ToNormalizedString()}", current.Version, current.Version, "same-version");
        }

        var switched = await SwitchAsync(pluginId, current.Version, install.Version, cancellationToken);
        if (!switched.Succeeded)
        {
            return switched;
        }

        var period = options.Value.UpdateObservationPeriod;
        if (period > TimeSpan.Zero)
        {
            _observations[pluginId] = new PluginUpdateObservation(pluginId, current.Version, install.Version, time.GetUtcNow() + period);
        }

        _available.TryRemove(pluginId, out _);
        PluginLog.PluginUpdated(logger, pluginId, current.Version, install.Version);
        return switched with { Code = "updated" };
    }

    /// <inheritdoc />
    public Task<PluginUpdateResult> RollbackAsync(string pluginId, CancellationToken cancellationToken = default) =>
        RollbackCoreAsync(pluginId, null, cancellationToken);

    /// <summary>自动故障恢复只允许改变故障所属 Shell，排队期间换代即停止。</summary>
    internal Task<PluginUpdateResult> RollbackAsync(string pluginId, ShellContext expectedShell, CancellationToken cancellationToken) =>
        RollbackCoreAsync(pluginId, expectedShell, cancellationToken);

    private async Task<PluginUpdateResult> RollbackCoreAsync(string pluginId, ShellContext? expectedShell, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        if (!shells.IsReady)
        {
            return new PluginUpdateResult(false, "站点还没就绪", Code: "not-ready");
        }

        var currentShell = shells.Current;
        if (expectedShell is not null && !ReferenceEquals(currentShell, expectedShell))
        {
            return new PluginUpdateResult(false, "故障所属 Shell 已被替换，忽略旧故障回滚", Code: "superseded");
        }
        var current = currentShell.Descriptor.Plugins.FirstOrDefault(p => p.Id == pluginId);
        if (current.Id is null)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 没有启用", Code: "not-enabled");
        }

        var state = (await states.LoadAsync(cancellationToken)).GetValueOrDefault(pluginId);
        var previous = FindObservation(pluginId)?.From ?? state?.PreviousVersion;
        if (previous is null)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 没有记录上一版本，没法回滚", current.Version, Code: "no-previous");
        }

        if (previous == current.Version)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 已经在 {previous.ToNormalizedString()}", current.Version, current.Version, "same-version");
        }

        await catalog.RefreshAsync(cancellationToken);
        if (!catalog.Find(pluginId).Any(d => d.Version == previous))
        {
            return new PluginUpdateResult(false, $"上一版本 {previous.ToNormalizedString()} 的包已经不在了，没法回滚", current.Version, previous, "not-installed");
        }

        var switched = await SwitchAsync(pluginId, current.Version, previous, cancellationToken, expectedShell);
        if (!switched.Succeeded)
        {
            return switched;
        }

        _observations.TryRemove(pluginId, out _);
        PluginLog.PluginRolledBack(logger, pluginId, current.Version, previous);
        return switched with { Code = "rolled-back" };
    }

    /// <inheritdoc />
    public async Task<bool> SetAutoUpdateAsync(string pluginId, bool enabled, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        var state = (await states.LoadAsync(cancellationToken)).GetValueOrDefault(pluginId);
        if (state is null)
        {
            return false;
        }

        await states.SaveAsync(state with { AutoUpdate = enabled }, cancellationToken);
        return true;
    }

    /// <summary>已安装记录里的包 ID（nuspec 的 id）；没记录就当作与插件 ID 相同。</summary>
    private string PackageIdOf(string pluginId, SemanticVersion version)
    {
        var records = installer.Installed().Where(p => p.Id == pluginId).ToList();
        var record = records.FirstOrDefault(p => p.Version == version.ToNormalizedString()) ?? records.FirstOrDefault();
        return record?.PackageId is { Length: > 0 } packageId ? packageId : pluginId;
    }

    /// <summary>把站点描述里的版本换掉并重建 Shell（<see cref="ShellSwitch"/>）；构建失败则描述不动（旧 Shell 照常服务），保存冲突则这次切换不算数（码 <c>conflict</c>）。</summary>
    private async Task<PluginUpdateResult> SwitchAsync(string pluginId, SemanticVersion from, SemanticVersion to, CancellationToken cancellationToken, ShellContext? expectedShell = null)
    {
        await using var packageMutation = packageLock is null ? null : await packageLock.AcquireAsync(PluginInstaller.LockPrefix + pluginId, cancellationToken);
        await _switching.WaitAsync(cancellationToken);
        try
        {
            var currentShell = shells.Current;
            if ((expectedShell is not null && !ReferenceEquals(currentShell, expectedShell)) ||
                currentShell.Descriptor.Plugins.FirstOrDefault(p => p.Id == pluginId).Version != from)
            {
                return new PluginUpdateResult(false, "站点已切换该插件，请按当前版本重试", Code: "superseded");
            }
            var descriptor = currentShell.Descriptor;
            var plugins = descriptor.Plugins.Select(p => p.Id == pluginId ? new PluginRef(p.Id, to) : p).ToList();
            var next = descriptor with { Version = descriptor.Version + 1, Plugins = plugins };
            var result = await ShellSwitch.ApplyAsync(shells, descriptors, next, cancellationToken);
            return result.Kind switch
            {
                ShellChangeKind.Applied => new PluginUpdateResult(true, null, from, to),
                ShellChangeKind.BuildFailed => new PluginUpdateResult(false, $"切到 {to.ToNormalizedString()} 时 Shell 构建失败（步骤 {result.Step}，插件 {result.PluginId ?? "-"}）：{result.Message}；站点仍在 {from.ToNormalizedString()}", from, to, "build-failed"),
                _ => new PluginUpdateResult(false, $"切到 {to.ToNormalizedString()} 时站点描述被别的节点改过：{result.Message}；这次切换没有保存", from, to, "conflict"),
            };
        }
        finally
        {
            _switching.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _switching.Dispose();

    private void Expire()
    {
        var now = time.GetUtcNow();
        var current = VersionsInUse();
        foreach (var (id, observation) in _observations)
        {
            if (observation.Until <= now || current.GetValueOrDefault(id) != observation.To)
            {
                _observations.TryRemove(new KeyValuePair<string, PluginUpdateObservation>(id, observation));
            }
        }
    }

    private Dictionary<string, SemanticVersion> VersionsInUse() =>
        (shells.IsReady ? shells.Current.Descriptor.Plugins : []).ToDictionary(static p => p.Id, static p => p.Version, StringComparer.Ordinal);
}

/// <summary>
/// 定时检查更新（<c>Plugins:UpdateCheckInterval</c>，≤0 关闭），开了自动更新的插件检查到新版本就更新；
/// 有主题安装器时顺带查一遍有来源记录的已安装主题（照 WordPress 的 <c>wp_update_plugins</c> 与 <c>wp_update_themes</c> 同一个计划任务），
/// 结果进 <see cref="IThemeInstaller.Available"/>，主题页的「有新版本可用」与菜单角标读它。主题没有自动更新。
/// </summary>
public sealed class PluginUpdateChecker(IPluginUpdater updater, IPluginStateStore states, IOptions<PluginOptions> options, TimeProvider time, ILogger<PluginUpdateChecker> logger, IThemeInstaller? themes = null) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.UpdateCheckInterval;
        if (interval <= TimeSpan.Zero)
        {
            return;
        }

        using var timer = new PeriodicTimer(interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>检查一次并执行自动更新；给测试与命令行直接调用。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>自动更新了的插件数。</returns>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var updated = await PluginsAsync(cancellationToken);
        await ThemesAsync(cancellationToken);
        return updated;
    }

    /// <summary>主题那一半：只刷新可用更新；查不了（源连不上等）记一条警告，不影响插件那一半。</summary>
    private async Task ThemesAsync(CancellationToken cancellationToken)
    {
        if (themes is null)
        {
            return;
        }

        try
        {
            _ = await themes.CheckAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PluginLog.ThemeUpdateCheckFailed(logger, ex);
        }
    }

    private async Task<int> PluginsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var available = await updater.CheckAsync(cancellationToken);
            if (available.Count == 0 || !options.Value.AllowRuntimeInstall)
            {
                return 0;
            }

            var all = await states.LoadAsync(cancellationToken);
            var updated = 0;
            foreach (var update in available)
            {
                if (all.GetValueOrDefault(update.Id)?.AutoUpdate != true)
                {
                    continue;
                }

                var result = await updater.UpdateAsync(update.Id, update.Latest.ToNormalizedString(), cancellationToken);
                if (result.Succeeded)
                {
                    updated++;
                }
                else
                {
                    PluginLog.AutoUpdateFailed(logger, update.Id, result.Message ?? "未知原因");
                }
            }

            return updated;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PluginLog.UpdateCheckFailed(logger, ex);
            return 0;
        }
    }
}
