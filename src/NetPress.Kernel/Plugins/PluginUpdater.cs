using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Plugins;
using NetPress.Shells;
using NuGet.Versioning;

namespace NetPress.Kernel.Plugins;

/// <summary>一个可用的更新：已启用的版本与插件源上最新的兼容版本。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Current">现在启用的版本。</param>
/// <param name="Latest">源上最新的兼容版本（与当前同为预发布才考虑预发布）。</param>
/// <param name="Source">提供最新版本的插件源名。</param>
/// <param name="CheckedAt">检查时间。</param>
public sealed record PluginUpdateInfo(string Id, SemanticVersion Current, SemanticVersion Latest, string Source, DateTimeOffset CheckedAt)
{
    /// <summary>目标版本的包文件 SHA-256（市场源提供，更新时强校验）。</summary>
    public string? Sha256 { get; init; }

    /// <summary>目标版本的包文件大小（字节，市场源提供）。</summary>
    public long? Size { get; init; }

    /// <summary>目标包在源中的包 ID（默认同插件 ID）。</summary>
    public string? PackageId { get; init; }

    /// <summary>目标版本要求的宿主版本约束（<c>requires.netpress</c>）。</summary>
    public string? RequiresNetPress { get; init; }
}

/// <summary>插件更新触发方式（显式区分手动更新与后台自动更新，用于坏版本抑制策略）。</summary>
public enum PluginUpdateTrigger
{
    /// <summary>管理员手动触发（允许显式重试曾被抑制的版本，成功后解除抑制）。</summary>
    Manual,

    /// <summary>后台定时自动更新（自动跳过已被熔断回滚抑制的坏版本，仅尝试更高兼容版本并在切换成功后解除抑制）。</summary>
    AutoUpdate,
}

/// <summary>更新 / 回滚的结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="Message">失败原因或说明。</param>
/// <param name="From">切换前的版本。</param>
/// <param name="To">切换后的版本。</param>
/// <param name="Code">机器可读的结果码：<c>immutable</c>（不可变部署）、<c>not-ready</c>、<c>not-enabled</c>、<c>not-installed</c>、<c>install-failed</c>、<c>same-version</c>、<c>not-newer</c>、<c>host-version</c>、<c>candidate-changed</c>、<c>source-unavailable</c>、<c>package-mismatch</c>、<c>suppressed</c>、<c>no-bundled</c>、<c>not-overridden</c>、<c>package-store</c>、<c>build-failed</c>、<c>conflict</c>（保存描述时别的节点刚改过，这次切换不算数）、<c>no-previous</c>、<c>not-suspended</c>、<c>built-in</c>、<c>auto-suspend-disabled</c>；成功为 <c>updated</c> / <c>rolled-back</c> / <c>restored-bundled</c> / <c>resumed</c> / <c>suspended</c> / <c>unchanged</c>。</param>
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

    /// <summary>存在更高版本但不兼容当前宿主版本的提示（不计入可执行更新队列）。</summary>
    IReadOnlyList<PluginIncompatibleUpdateInfo> Incompatible => [];

    /// <summary>最近一次执行检查更新的时间（UTC，即使无可用更新也会记录）。</summary>
    DateTimeOffset? LastCheckedAt => null;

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

    /// <summary>按明确触发方式执行更新（后台自动更新传入 <see cref="PluginUpdateTrigger.AutoUpdate"/> 以遵守坏版本抑制）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="version">目标版本。</param>
    /// <param name="trigger">触发方式。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<PluginUpdateResult> UpdateAsync(string pluginId, string? version, PluginUpdateTrigger trigger, CancellationToken cancellationToken = default) =>
        UpdateAsync(pluginId, version, cancellationToken);

    /// <summary>回滚到激活状态里记的上一版本（必须还装着）。回滚不触发升级回调。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<PluginUpdateResult> RollbackAsync(string pluginId, CancellationToken cancellationToken = default);

    /// <summary>恢复随附版本：先强制切换 Shell 加载 <see cref="PluginOrigin.Bundled"/>，再移除已安装的覆盖包与共享库记录；保留启用状态与业务数据，不执行整插件卸载回调。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<PluginUpdateResult> RestoreBundledAsync(string pluginId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PluginUpdateResult(false, "当前更新器不支持恢复随附版本", Code: "unsupported"));

    /// <summary>开关某个插件的自动更新（检查到新版本就更新）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="enabled">是否开启。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>插件有激活记录则为 <see langword="true"/>。</returns>
    Task<bool> SetAutoUpdateAsync(string pluginId, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>某个插件是否在更新后的观察期内（本进程缓存视图）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <returns>观察记录或 <see langword="null"/>。</returns>
    PluginUpdateObservation? FindObservation(string pluginId);

    /// <summary>从持久化状态读取权威观察期记录（跨重启、多节点一致；其他插件/主题推进站点描述版本不清除观察期）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>有效观察记录或 <see langword="null"/>。</returns>
    Task<PluginUpdateObservation?> FindObservationAsync(string pluginId, CancellationToken cancellationToken = default) =>
        Task.FromResult(FindObservation(pluginId));
}

/// <summary><see cref="IPluginUpdater"/> 的实现（宿主单例）。</summary>
public sealed class PluginUpdater : IPluginUpdater, IDisposable
{
    private readonly IPluginInstaller _installer;
    private readonly IPluginCatalog _catalog;
    private readonly ShellHost _shells;
    private readonly IPluginStateStore _states;
    private readonly IOptions<PluginOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<PluginUpdater> _logger;
    private readonly IShellDescriptorStore? _descriptors;
    private readonly SiteMutationLock? _mutationLock;

    private readonly ConcurrentDictionary<string, PluginUpdateInfo> _available = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PluginIncompatibleUpdateInfo> _incompatible = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PluginUpdateObservation> _observations = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _switching = new(1, 1);
    private long _lastCheckedTicks;

    /// <summary>创建插件更新器（兼容既有构造函数签名）。</summary>
    public PluginUpdater(
        IPluginInstaller installer,
        IPluginCatalog catalog,
        ShellHost shells,
        IPluginStateStore states,
        IOptions<PluginOptions> options,
        TimeProvider time,
        ILogger<PluginUpdater> logger,
        IShellDescriptorStore? descriptors = null,
        IDistributedLock? packageLock = null)
        : this(installer, catalog, shells, states, options, time, logger, descriptors, packageLock is null ? null : SiteMutationLock.For(packageLock))
    {
    }

    /// <summary>创建插件更新器并使用宿主的单站点写锁协调切换与恢复操作。</summary>
    [ActivatorUtilitiesConstructor]
    public PluginUpdater(
        IPluginInstaller installer,
        IPluginCatalog catalog,
        ShellHost shells,
        IPluginStateStore states,
        IOptions<PluginOptions> options,
        TimeProvider time,
        ILogger<PluginUpdater> logger,
        IShellDescriptorStore? descriptors,
        SiteMutationLock? mutationLock,
        IDistributedLock? packageLock = null)
    {
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(shells);
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _installer = installer;
        _catalog = catalog;
        _shells = shells;
        _states = states;
        _options = options;
        _time = time;
        _logger = logger;
        _descriptors = descriptors;
        _mutationLock = mutationLock ?? (packageLock is null ? null : SiteMutationLock.For(packageLock));
    }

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
    public IReadOnlyList<PluginIncompatibleUpdateInfo> Incompatible
    {
        get
        {
            var current = VersionsInUse();
            return [.. _incompatible.Values.Where(u => current.GetValueOrDefault(u.Id) == u.Current).OrderBy(static u => u.Id, StringComparer.Ordinal)];
        }
    }

    /// <inheritdoc />
    public DateTimeOffset? LastCheckedAt =>
        Interlocked.Read(ref _lastCheckedTicks) is var ticks && ticks > 0
            ? new DateTimeOffset(ticks, TimeSpan.Zero)
            : null;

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
    public async Task<PluginUpdateObservation?> FindObservationAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        Expire();
        if (!_shells.IsReady)
        {
            return null;
        }

        var currentVersion = _shells.Current.Descriptor.Plugins.FirstOrDefault(p => p.Id == pluginId).Version;
        if (currentVersion is null)
        {
            _observations.TryRemove(pluginId, out _);
            return null;
        }

        var now = _time.GetUtcNow();
        try
        {
            var persisted = (await _states.LoadAsync(cancellationToken)).GetValueOrDefault(pluginId);
            if (persisted?.ObservationFrom is { } from
                && persisted.ObservationTo is { } to
                && persisted.ObservationUntil is { } until)
            {
                if (until > now && currentVersion == to)
                {
                    var observation = new PluginUpdateObservation(pluginId, from, to, until);
                    _observations[pluginId] = observation;
                    return observation;
                }

                _observations.TryRemove(pluginId, out _);
                return null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PluginLog.UpdateCheckFailed(_logger, ex);
        }

        return _observations.TryGetValue(pluginId, out var local) && local.Until > now && local.To == currentVersion
            ? local
            : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PluginUpdateInfo>> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!_shells.IsReady)
        {
            return Available;
        }

        var now = _time.GetUtcNow();
        var installedRecords = _installer.Installed();
        var foundAvailable = new HashSet<string>(StringComparer.Ordinal);
        var foundIncompatible = new HashSet<string>(StringComparer.Ordinal);

        // 仅按当前 Shell 实际加载的来源判断资格（支持 Installed 与 Bundled；绝不把 Development 或 BuiltIn 混入更新队列）。
        foreach (var loaded in _shells.Current.Plugins)
        {
            var origin = loaded.Loaded.Descriptor.Origin;
            if (origin is not (PluginOrigin.Installed or PluginOrigin.Bundled))
            {
                continue;
            }

            var pluginId = loaded.Context.Id;
            var currentVersion = loaded.Context.Version;
            var boundSources = ResolveBoundSources(pluginId, currentVersion, origin, installedRecords, out var hasBoundPolicy);
            if (hasBoundPolicy && boundSources.Count == 0)
            {
                continue;
            }

            var packageId = origin == PluginOrigin.Installed ? PackageIdOf(pluginId, currentVersion, installedRecords) : pluginId;
            var allVersions = new List<PluginPackageInfo>();
            var failedSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (boundSources.Count > 0)
            {
                foreach (var sourceName in boundSources)
                {
                    var part = await _installer.VersionsWithStatusAsync(packageId, sourceName, cancellationToken);
                    allVersions.AddRange(part.Versions);
                    foreach (var failed in part.FailedSources)
                    {
                        failedSources.Add(failed);
                    }
                }
            }
            else
            {
                var part = await _installer.VersionsWithStatusAsync(packageId, cancellationToken: cancellationToken);
                allVersions.AddRange(part.Versions);
                foreach (var failed in part.FailedSources)
                {
                    failedSources.Add(failed);
                }
            }

            var higher = allVersions
                .Select(static v => (Info: v, Version: SemanticVersion.TryParse(v.Version, out var parsed) ? parsed : null))
                .Where(c => c.Version is not null && c.Version > currentVersion && (currentVersion.IsPrerelease || !c.Version.IsPrerelease))
                .OrderByDescending(static c => c.Version)
                .ThenByDescending(c => SourcePriority(c.Info.Source))
                .ToList();

            var compatible = higher
                .Where(static c => c.Info.HostCompatible && MarketplaceFeed.IsHostCompatible(c.Info.RequiresNetPress))
                .ToList();
            var incompatible = higher
                .Where(static c => !c.Info.HostCompatible || !MarketplaceFeed.IsHostCompatible(c.Info.RequiresNetPress))
                .ToList();

            if (compatible.Count > 0)
            {
                var best = compatible[0];
                if (_available.TryGetValue(pluginId, out var prev)
                    && prev.Current == currentVersion
                    && failedSources.Contains(prev.Source)
                    && prev.Latest >= best.Version!)
                {
                    foundAvailable.Add(pluginId);
                }
                else
                {
                    _available[pluginId] = new PluginUpdateInfo(pluginId, currentVersion, best.Version!, best.Info.Source, now)
                    {
                        Sha256 = best.Info.Sha256,
                        Size = best.Info.Size,
                        PackageId = packageId,
                        RequiresNetPress = best.Info.RequiresNetPress,
                    };
                    foundAvailable.Add(pluginId);
                    PluginLog.UpdateAvailable(_logger, pluginId, currentVersion, best.Version!, best.Info.Source);
                }
            }
            else if (failedSources.Count > 0
                && _available.TryGetValue(pluginId, out var prev)
                && prev.Current == currentVersion
                && failedSources.Contains(prev.Source))
            {
                // 提供先前候选的源此次不可用：保留上次检查结果，不把源故障静默抹成「全部最新」。
                foundAvailable.Add(pluginId);
            }

            var topCompat = _available.TryGetValue(pluginId, out var activeAvail) && foundAvailable.Contains(pluginId)
                ? activeAvail.Latest
                : null;
            var topIncompat = incompatible.FirstOrDefault(c => topCompat is null || c.Version! > topCompat);
            if (topIncompat.Version is not null)
            {
                _incompatible[pluginId] = new PluginIncompatibleUpdateInfo(
                    pluginId,
                    currentVersion,
                    topIncompat.Version,
                    topIncompat.Info.RequiresNetPress ?? "*",
                    topIncompat.Info.Source,
                    now);
                foundIncompatible.Add(pluginId);
            }
            else if (failedSources.Count > 0
                && _incompatible.TryGetValue(pluginId, out var prevIncompat)
                && prevIncompat.Current == currentVersion
                && failedSources.Contains(prevIncompat.Source))
            {
                foundIncompatible.Add(pluginId);
            }
        }

        foreach (var stale in _available.Keys.Where(k => !foundAvailable.Contains(k)).ToList())
        {
            _available.TryRemove(stale, out _);
        }

        foreach (var stale in _incompatible.Keys.Where(k => !foundIncompatible.Contains(k)).ToList())
        {
            _incompatible.TryRemove(stale, out _);
        }

        Interlocked.Exchange(ref _lastCheckedTicks, now.UtcTicks);
        return Available;
    }

    /// <inheritdoc />
    public Task<PluginUpdateResult> UpdateAsync(string pluginId, string? version = null, CancellationToken cancellationToken = default) =>
        UpdateAsync(pluginId, version, PluginUpdateTrigger.Manual, cancellationToken);

    /// <inheritdoc />
    public async Task<PluginUpdateResult> UpdateAsync(string pluginId, string? version, PluginUpdateTrigger trigger, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        if (!_options.Value.AllowRuntimeInstall)
        {
            return new PluginUpdateResult(false, "不可变部署模式（Plugins:AllowRuntimeInstall=false）：不能更新插件，换镜像或程序目录升级", Code: "immutable");
        }

        if (!_shells.IsReady)
        {
            return new PluginUpdateResult(false, "站点还没就绪", Code: "not-ready");
        }

        var loaded = _shells.Current.Plugins.FirstOrDefault(p => p.Context.Id == pluginId);
        if (loaded is null)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 没有启用，直接安装想要的版本再启用即可", Code: "not-enabled");
        }

        var origin = loaded.Loaded.Descriptor.Origin;
        if (origin is not (PluginOrigin.Installed or PluginOrigin.Bundled))
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 当前以 {origin} 来源运行，不支持在线更新", loaded.Context.Version, Code: origin == PluginOrigin.BuiltIn ? "built-in" : "not-installed");
        }

        var currentVersion = loaded.Context.Version;
        var requestedVersion = string.IsNullOrWhiteSpace(version) ? null : version.Trim();
        SemanticVersion? parsedRequested = null;
        if (requestedVersion is not null && SemanticVersion.TryParse(requestedVersion, out var parsed))
        {
            parsedRequested = parsed;
            if (parsed == currentVersion)
            {
                return new PluginUpdateResult(false, $"插件 {pluginId} 已经是 {currentVersion.ToNormalizedString()}", currentVersion, currentVersion, "same-version");
            }

            if (parsed < currentVersion)
            {
                return new PluginUpdateResult(false, $"目标版本 {parsed.ToNormalizedString()} 不高于当前版本 {currentVersion.ToNormalizedString()}，降级请使用回滚或显式安装", currentVersion, parsed, "not-newer");
            }
        }

        if (_installer is PluginInstaller && _options.Value.InstallDirectory is not { Length: > 0 })
        {
            return new PluginUpdateResult(false, "没有配置安装目录（Plugins:InstallDirectory）", currentVersion, Code: "install-directory");
        }

        var currentState = (await _states.LoadAsync(cancellationToken)).GetValueOrDefault(pluginId);
        var suppressed = currentState?.SuppressedVersion;
        if (trigger == PluginUpdateTrigger.AutoUpdate && suppressed is not null && parsedRequested is not null && parsedRequested <= suppressed)
        {
            return new PluginUpdateResult(false, $"版本 {parsedRequested.ToNormalizedString()} 曾因观察期故障自动回滚，自动更新已抑制该版本", currentVersion, parsedRequested, "suppressed");
        }

        var installedRecords = _installer.Installed();
        var boundSources = ResolveBoundSources(pluginId, currentVersion, origin, installedRecords, out var hasBoundPolicy);
        var packageId = origin == PluginOrigin.Installed ? PackageIdOf(pluginId, currentVersion, installedRecords) : pluginId;
        string? targetSource = null;
        string? targetSha256 = null;
        var targetVersion = requestedVersion;

        if (_available.TryGetValue(pluginId, out var cached)
            && cached.Current == currentVersion
            && (parsedRequested is null || cached.Latest == parsedRequested))
        {
            if (trigger == PluginUpdateTrigger.AutoUpdate && suppressed is not null && cached.Latest <= suppressed)
            {
                return new PluginUpdateResult(false, $"版本 {cached.Latest.ToNormalizedString()} 曾因观察期故障自动回滚，自动更新已抑制该版本", currentVersion, cached.Latest, "suppressed");
            }

            var verify = await _installer.VersionsWithStatusAsync(packageId, cached.Source, cancellationToken);
            if (verify.FailedSources.Contains(cached.Source, StringComparer.OrdinalIgnoreCase))
            {
                return new PluginUpdateResult(false, $"插件源 {cached.Source} 暂不可用，请稍后重试", currentVersion, cached.Latest, "source-unavailable");
            }

            var live = verify.Versions.FirstOrDefault(v =>
                string.Equals(v.Source, cached.Source, StringComparison.OrdinalIgnoreCase)
                && SemanticVersion.TryParse(v.Version, out var parsedLive)
                && parsedLive == cached.Latest);
            if (live is null)
            {
                return new PluginUpdateResult(false, $"源 {cached.Source} 上的候选版本 {cached.Latest.ToNormalizedString()} 已不存在，请重新检查更新", currentVersion, cached.Latest, "candidate-changed");
            }

            if (!string.IsNullOrWhiteSpace(cached.Sha256)
                && !string.Equals(cached.Sha256, live.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return new PluginUpdateResult(false, $"源 {cached.Source} 上的候选版本 {cached.Latest.ToNormalizedString()} 校验摘要已变动，请重新检查更新", currentVersion, cached.Latest, "candidate-changed");
            }

            if (!live.HostCompatible || !MarketplaceFeed.IsHostCompatible(live.RequiresNetPress))
            {
                return new PluginUpdateResult(false, $"目标版本 {cached.Latest.ToNormalizedString()} 要求 NetPress {live.RequiresNetPress ?? "未知"}，与当前版本不兼容", currentVersion, cached.Latest, "host-version");
            }

            targetVersion = cached.Latest.ToNormalizedString();
            targetSource = cached.Source;
            targetSha256 = live.Sha256 ?? cached.Sha256;
        }
        else
        {
            var allVersions = new List<PluginPackageInfo>();
            if (boundSources.Count > 0)
            {
                foreach (var sourceName in boundSources)
                {
                    var part = await _installer.VersionsWithStatusAsync(packageId, sourceName, cancellationToken);
                    allVersions.AddRange(part.Versions);
                }
            }
            else if (!hasBoundPolicy || trigger == PluginUpdateTrigger.Manual)
            {
                var part = await _installer.VersionsWithStatusAsync(packageId, cancellationToken: cancellationToken);
                allVersions.AddRange(part.Versions);
            }

            if (parsedRequested is not null)
            {
                var matches = allVersions
                    .Where(v => SemanticVersion.TryParse(v.Version, out var parsedLive) && parsedLive == parsedRequested)
                    .OrderByDescending(v => SourcePriority(v.Source))
                    .ToList();
                var chosen = matches.FirstOrDefault(static v => v.HostCompatible && MarketplaceFeed.IsHostCompatible(v.RequiresNetPress))
                    ?? matches.FirstOrDefault();
                if (chosen is not null)
                {
                    if (!chosen.HostCompatible || !MarketplaceFeed.IsHostCompatible(chosen.RequiresNetPress))
                    {
                        return new PluginUpdateResult(false, $"目标版本 {parsedRequested.ToNormalizedString()} 要求 NetPress {chosen.RequiresNetPress ?? "未知"}，与当前版本不兼容", currentVersion, parsedRequested, "host-version");
                    }

                    targetVersion = chosen.Version;
                    targetSource = chosen.Source;
                    targetSha256 = chosen.Sha256;
                }
            }
            else
            {
                var higher = allVersions
                    .Select(static v => (Info: v, Version: SemanticVersion.TryParse(v.Version, out var parsedLive) ? parsedLive : null))
                    .Where(c => c.Version is not null && c.Version > currentVersion && (currentVersion.IsPrerelease || !c.Version.IsPrerelease))
                    .OrderByDescending(static c => c.Version)
                    .ThenByDescending(c => SourcePriority(c.Info.Source))
                    .ToList();
                var compatible = higher.FirstOrDefault(static c => c.Info.HostCompatible && MarketplaceFeed.IsHostCompatible(c.Info.RequiresNetPress));
                if (compatible.Version is not null)
                {
                    if (trigger == PluginUpdateTrigger.AutoUpdate && suppressed is not null && compatible.Version <= suppressed)
                    {
                        return new PluginUpdateResult(false, $"版本 {compatible.Version.ToNormalizedString()} 曾因观察期故障自动回滚，自动更新已抑制该版本", currentVersion, compatible.Version, "suppressed");
                    }

                    targetVersion = compatible.Version.ToNormalizedString();
                    targetSource = compatible.Info.Source;
                    targetSha256 = compatible.Info.Sha256;
                }
                else if (higher.Count > 0)
                {
                    var latestIncompat = higher[0];
                    return new PluginUpdateResult(false, $"最新版本 {latestIncompat.Version!.ToNormalizedString()} 要求 NetPress {latestIncompat.Info.RequiresNetPress ?? "未知"}，与当前版本不兼容", currentVersion, latestIncompat.Version, "host-version");
                }
            }
        }

        var install = await _installer.InstallAsync(
            packageId,
            targetVersion,
            new PluginInstallOptions
            {
                KeepPreviousVersions = true,
                Source = targetSource,
                ExpectedSha256 = targetSha256,
            },
            cancellationToken);
        if (!install.Succeeded || install.Version is null)
        {
            var code = install.Findings.Any(static f => f.Code == "source")
                && _options.Value.ResolveEffectiveSources(targetSource).Count == 0
                ? "no-source"
                : "install-failed";
            return new PluginUpdateResult(false, install.Findings.Count > 0 ? install.Findings[^1].Message : $"没有装上 {pluginId} 的新版本", currentVersion, Code: code);
        }

        if (!string.Equals(install.Id, pluginId, StringComparison.Ordinal))
        {
            return new PluginUpdateResult(false, $"下载的包插件 ID（{install.Id}）与要更新的 {pluginId} 不一致", currentVersion, install.Version, "package-mismatch");
        }

        if (install.Version == currentVersion)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 已经是 {currentVersion.ToNormalizedString()}", currentVersion, currentVersion, "same-version");
        }

        if (install.Version < currentVersion)
        {
            return new PluginUpdateResult(false, $"下载的版本 {install.Version.ToNormalizedString()} 不高于当前版本 {currentVersion.ToNormalizedString()}", currentVersion, install.Version, "not-newer");
        }

        if (trigger == PluginUpdateTrigger.AutoUpdate && suppressed is not null && install.Version <= suppressed)
        {
            return new PluginUpdateResult(false, $"版本 {install.Version.ToNormalizedString()} 曾因观察期故障自动回滚，自动更新已抑制该版本", currentVersion, install.Version, "suppressed");
        }

        var period = _options.Value.UpdateObservationPeriod;
        var until = period > TimeSpan.Zero ? _time.GetUtcNow() + period : (DateTimeOffset?)null;
        var clearSuppression = suppressed is not null;
        var switched = await SwitchAsync(
            pluginId,
            currentVersion,
            install.Version,
            cancellationToken,
            buildMutation: nextDescriptorVersion => new PluginUpdateStateMutation
            {
                PluginId = pluginId,
                UpdateObservation = true,
                ObservationFrom = until is not null ? currentVersion : null,
                ObservationTo = until is not null ? install.Version : null,
                ObservationUntil = until,
                ObservationDescriptorVersion = until is not null ? nextDescriptorVersion : null,
                UpdateSuppression = clearSuppression,
                SuppressedVersion = null,
            });
        if (!switched.Succeeded)
        {
            return switched;
        }

        if (until is not null)
        {
            _observations[pluginId] = new PluginUpdateObservation(pluginId, currentVersion, install.Version, until.Value);
        }
        else
        {
            _observations.TryRemove(pluginId, out _);
        }

        _available.TryRemove(pluginId, out _);
        if (_incompatible.TryGetValue(pluginId, out var existingIncompat))
        {
            if (install.Version >= existingIncompat.Latest)
            {
                _incompatible.TryRemove(pluginId, out _);
            }
            else
            {
                _incompatible[pluginId] = existingIncompat with { Current = install.Version };
            }
        }

        PluginLog.PluginUpdated(_logger, pluginId, currentVersion, install.Version);
        return switched with { Code = "updated" };
    }

    /// <inheritdoc />
    public Task<PluginUpdateResult> RollbackAsync(string pluginId, CancellationToken cancellationToken = default) =>
        RollbackCoreAsync(pluginId, null, suppressFaultyVersion: false, cancellationToken);

    /// <summary>自动故障恢复只允许改变故障所属 Shell，排队期间换代即停止；成功后原子写入坏版本抑制并清空观察期。</summary>
    internal Task<PluginUpdateResult> RollbackAsync(string pluginId, ShellContext expectedShell, CancellationToken cancellationToken, bool suppressFaultyVersion = true) =>
        RollbackCoreAsync(pluginId, expectedShell, suppressFaultyVersion, cancellationToken);

    private async Task<PluginUpdateResult> RollbackCoreAsync(string pluginId, ShellContext? expectedShell, bool suppressFaultyVersion, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        if (!_shells.IsReady)
        {
            return new PluginUpdateResult(false, "站点还没就绪", Code: "not-ready");
        }

        var currentShell = _shells.Current;
        if (expectedShell is not null && !ReferenceEquals(currentShell, expectedShell))
        {
            return new PluginUpdateResult(false, "故障所属 Shell 已被替换，忽略旧故障回滚", Code: "superseded");
        }

        var current = currentShell.Descriptor.Plugins.FirstOrDefault(p => p.Id == pluginId);
        if (current.Id is null)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 没有启用", Code: "not-enabled");
        }

        var observation = await FindObservationAsync(pluginId, cancellationToken);
        var state = (await _states.LoadAsync(cancellationToken)).GetValueOrDefault(pluginId);
        var previous = observation?.From ?? state?.PreviousVersion;
        if (previous is null)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 没有记录上一版本，没法回滚", current.Version, Code: "no-previous");
        }

        if (previous == current.Version)
        {
            return new PluginUpdateResult(false, $"插件 {pluginId} 已经在 {previous.ToNormalizedString()}", current.Version, current.Version, "same-version");
        }

        await _catalog.RefreshAsync(cancellationToken);
        if (!_catalog.Find(pluginId).Any(d => d.Version == previous))
        {
            return new PluginUpdateResult(false, $"上一版本 {previous.ToNormalizedString()} 的包已经不在了，没法回滚", current.Version, previous, "not-installed");
        }

        var switched = await SwitchAsync(
            pluginId,
            current.Version,
            previous,
            cancellationToken,
            expectedShell: expectedShell,
            buildMutation: _ => new PluginUpdateStateMutation
            {
                PluginId = pluginId,
                UpdateObservation = true,
                ObservationFrom = null,
                ObservationTo = null,
                ObservationUntil = null,
                ObservationDescriptorVersion = null,
                UpdateSuppression = suppressFaultyVersion,
                SuppressedVersion = suppressFaultyVersion ? current.Version : null,
            });
        if (!switched.Succeeded)
        {
            return switched;
        }

        _observations.TryRemove(pluginId, out _);
        PluginLog.PluginRolledBack(_logger, pluginId, current.Version, previous);
        return switched with { Code = "rolled-back" };
    }

    /// <inheritdoc />
    public async Task<PluginUpdateResult> RestoreBundledAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        if (!_options.Value.AllowRuntimeInstall)
        {
            return new PluginUpdateResult(false, "不可变部署模式（Plugins:AllowRuntimeInstall=false）：不能修改覆盖包", Code: "immutable");
        }

        if (!_shells.IsReady)
        {
            return new PluginUpdateResult(false, "站点还没就绪", Code: "not-ready");
        }

        if (_installer is not PluginInstaller concreteInstaller)
        {
            return new PluginUpdateResult(false, "当前安装器不支持恢复随附版本", Code: "unsupported");
        }

        return await ExecuteMutationAsync("plugin-restore-bundled", async (lease, ct) =>
        {
            await _switching.WaitAsync(ct);
            try
            {
                await _catalog.RefreshAsync(ct);
                var bundled = _catalog.Find(pluginId).FirstOrDefault(static d => d.Origin == PluginOrigin.Bundled);
                if (bundled is null)
                {
                    return new PluginUpdateResult(false, $"插件 {pluginId} 没有随附版本", Code: "no-bundled");
                }

                var hasOverride = lease is not null
                    ? await concreteInstaller.HasOverridePackagesLockedAsync(lease, pluginId, ct)
                    : await concreteInstaller.HasOverridePackagesLockedAsync(pluginId, ct);
                if (!hasOverride)
                {
                    return new PluginUpdateResult(false, $"插件 {pluginId} 当前没有已安装的覆盖包", bundled.Version, bundled.Version, "not-overridden");
                }

                var descriptor = (_descriptors is null ? null : await _descriptors.LoadAsync(ct)) ?? _shells.Current.Descriptor;
                var currentRef = descriptor.Plugins.FirstOrDefault(p => p.Id == pluginId);
                var fromVersion = currentRef.Id is not null ? currentRef.Version : _catalog.Find(pluginId).FirstOrDefault(static d => d.Origin == PluginOrigin.Installed)?.Version;
                var clearMutation = new PluginUpdateStateMutation
                {
                    PluginId = pluginId,
                    UpdateObservation = true,
                    ObservationFrom = null,
                    ObservationTo = null,
                    ObservationUntil = null,
                    ObservationDescriptorVersion = null,
                    UpdateSuppression = true,
                    SuppressedVersion = null,
                };

                if (currentRef.Id is not null)
                {
                    // 即使随附版与覆盖包同版本号，也显式按 Origin=Bundled 构建并先切上，验证成功后再移除覆盖包。
                    var nextPlugins = descriptor.Plugins.Select(p => p.Id == pluginId ? new PluginRef(p.Id, bundled.Version) : p).ToList();
                    var next = descriptor with { Version = descriptor.Version + 1, Plugins = nextPlugins };
                    var preferred = new Dictionary<string, PluginOrigin>(StringComparer.Ordinal) { [pluginId] = PluginOrigin.Bundled };
                    var result = await ShellSwitch.ApplyWithStateAsync(_shells, _descriptors, next, clearMutation, preferred, ct);
                    if (!result.Succeeded)
                    {
                        return result.Kind == ShellChangeKind.BuildFailed
                            ? new PluginUpdateResult(false, $"恢复随附版本 {bundled.Version.ToNormalizedString()} 时 Shell 构建失败（步骤 {result.Step}，插件 {result.PluginId ?? "-"}）：{result.Message}", fromVersion, bundled.Version, "build-failed")
                            : new PluginUpdateResult(false, $"恢复随附版本 {bundled.Version.ToNormalizedString()} 时站点描述被别的节点改过：{result.Message}", fromVersion, bundled.Version, "conflict");
                    }

                    if (_descriptors is null || !_descriptors.SupportsAtomicPluginStateMutation)
                    {
                        await _states.ApplyUpdateMutationAsync(clearMutation, CancellationToken.None);
                    }
                }
                else
                {
                    await _states.ApplyUpdateMutationAsync(clearMutation, ct);
                }

                var removed = lease is not null
                    ? await concreteInstaller.RemoveOverridePackagesLockedAsync(lease, pluginId, ct)
                    : await concreteInstaller.RemoveOverridePackagesLockedAsync(pluginId, ct);
                if (!removed.Succeeded)
                {
                    return new PluginUpdateResult(false, removed.Message ?? $"无法移除 {pluginId} 的覆盖包", fromVersion, bundled.Version, removed.Code ?? "package-store");
                }

                _observations.TryRemove(pluginId, out _);
                _available.TryRemove(pluginId, out _);
                _incompatible.TryRemove(pluginId, out _);
                return new PluginUpdateResult(true, null, fromVersion, bundled.Version, "restored-bundled");
            }
            finally
            {
                _switching.Release();
            }
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> SetAutoUpdateAsync(string pluginId, bool enabled, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        return _states.SetAutoUpdateAsync(pluginId, enabled, cancellationToken);
    }

    /// <summary>按运行来源决定该插件优先查询的源列表；上传包、URL 安装包或原源已移除时不阻塞更新检查，按插件 ID 在全部生效源中自动匹配。</summary>
    private List<string> ResolveBoundSources(string pluginId, SemanticVersion version, PluginOrigin origin, IReadOnlyList<InstalledPackageInfo> installedRecords, out bool hasBoundPolicy)
    {
        var effective = _options.Value.ResolveEffectiveSources();
        if (origin == PluginOrigin.Bundled)
        {
            var official = effective.FirstOrDefault(static s => string.Equals(s.Name, PluginOptions.OfficialMarketplaceSourceName, StringComparison.OrdinalIgnoreCase));
            if (official is not null)
            {
                hasBoundPolicy = true;
                return [official.Name];
            }

            var marketplaces = effective.Where(static s => s.IsMarketplace).Select(static s => s.Name).ToList();
            if (marketplaces.Count > 0)
            {
                hasBoundPolicy = true;
                return marketplaces;
            }

            // 离线私有环境未启用市场源但配置了私有源时，允许通过私有源升级随附插件
            hasBoundPolicy = false;
            return [];
        }

        var record = installedRecords.FirstOrDefault(p => p.Id == pluginId && string.Equals(p.Version, version.ToNormalizedString(), StringComparison.OrdinalIgnoreCase))
            ?? installedRecords.FirstOrDefault(p => p.Id == pluginId);
        if (record is null
            || string.Equals(record.Source, PackagePipeline.UploadSource, StringComparison.OrdinalIgnoreCase)
            || PackagePipeline.IsUrlSource(record.Source))
        {
            // 上传包、URL 安装包或无来源记录：按插件 ID 在全部生效插件源中自动匹配（哪个源有就用哪个）。
            hasBoundPolicy = false;
            return [];
        }

        var bound = effective.FirstOrDefault(s => string.Equals(s.Name, record.Source, StringComparison.OrdinalIgnoreCase));
        if (bound is not null)
        {
            hasBoundPolicy = true;
            return [bound.Name];
        }

        hasBoundPolicy = false;
        return [];
    }

    /// <summary>多源存在相同最高版本时的确定性优先级：官方应用市场优先，其次其他市场源，最后普通源。</summary>
    private int SourcePriority(string sourceName)
    {
        if (string.Equals(sourceName, PluginOptions.OfficialMarketplaceSourceName, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        return _options.Value.ResolveEffectiveSources().Any(s => string.Equals(s.Name, sourceName, StringComparison.OrdinalIgnoreCase) && s.IsMarketplace) ? 1 : 0;
    }

    /// <summary>已安装记录里的包 ID（nuspec 的 id）；没记录就当作与插件 ID 相同。</summary>
    private static string PackageIdOf(string pluginId, SemanticVersion version, IReadOnlyList<InstalledPackageInfo> installedRecords)
    {
        var records = installedRecords.Where(p => p.Id == pluginId).ToList();
        var record = records.FirstOrDefault(p => p.Version == version.ToNormalizedString()) ?? records.FirstOrDefault();
        return record?.PackageId is { Length: > 0 } packageId ? packageId : pluginId;
    }

    /// <summary>把站点描述里的版本换掉并重建 Shell（<see cref="ShellSwitch"/>）；构建失败则描述不动（旧 Shell 照常服务），保存冲突则这次切换不算数（码 <c>conflict</c>）。</summary>
    private Task<PluginUpdateResult> SwitchAsync(
        string pluginId,
        SemanticVersion from,
        SemanticVersion to,
        CancellationToken cancellationToken,
        ShellContext? expectedShell = null,
        Func<long, PluginUpdateStateMutation>? buildMutation = null) =>
        ExecuteMutationAsync("plugin-switch", async (_, ct) =>
        {
            await _switching.WaitAsync(ct);
            try
            {
                var currentShell = _shells.Current;
                if ((expectedShell is not null && !ReferenceEquals(currentShell, expectedShell)) ||
                    currentShell.Descriptor.Plugins.FirstOrDefault(p => p.Id == pluginId).Version != from)
                {
                    return new PluginUpdateResult(false, "站点已切换该插件，请按当前版本重试", Code: "superseded");
                }

                var descriptor = currentShell.Descriptor;
                var plugins = descriptor.Plugins.Select(p => p.Id == pluginId ? new PluginRef(p.Id, to) : p).ToList();
                var next = descriptor with { Version = descriptor.Version + 1, Plugins = plugins };
                var mutation = buildMutation?.Invoke(next.Version);
                var result = await ShellSwitch.ApplyWithStateAsync(_shells, _descriptors, next, mutation, preferredOrigins: null, ct);
                if (result.Kind == ShellChangeKind.Applied)
                {
                    if (mutation is not null && (_descriptors is null || !_descriptors.SupportsAtomicPluginStateMutation))
                    {
                        await _states.ApplyUpdateMutationAsync(mutation, CancellationToken.None);
                    }

                    return new PluginUpdateResult(true, null, from, to);
                }

                return result.Kind switch
                {
                    ShellChangeKind.BuildFailed => new PluginUpdateResult(false, $"切到 {to.ToNormalizedString()} 时 Shell 构建失败（步骤 {result.Step}，插件 {result.PluginId ?? "-"}）：{result.Message}；站点仍在 {from.ToNormalizedString()}", from, to, "build-failed"),
                    _ => new PluginUpdateResult(false, $"切到 {to.ToNormalizedString()} 时站点描述被别的节点改过：{result.Message}；这次切换没有保存", from, to, "conflict"),
                };
            }
            finally
            {
                _switching.Release();
            }
        }, cancellationToken);

    private Task<T> ExecuteMutationAsync<T>(string operation, Func<SiteMutationLease?, CancellationToken, Task<T>> action, CancellationToken cancellationToken) =>
        _mutationLock is null
            ? action(null, cancellationToken)
            : _mutationLock.ExecuteAsync(operation, (lease, ct) => action(lease, ct), cancellationToken);

    /// <inheritdoc />
    public void Dispose() => _switching.Dispose();

    private void Expire()
    {
        var now = _time.GetUtcNow();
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
        (_shells.IsReady ? _shells.Current.Descriptor.Plugins : []).ToDictionary(static p => p.Id, static p => p.Version, StringComparer.Ordinal);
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

                var result = await updater.UpdateAsync(update.Id, update.Latest.ToNormalizedString(), PluginUpdateTrigger.AutoUpdate, cancellationToken);
                if (result.Succeeded)
                {
                    updated++;
                }
                else if (result.Code != "suppressed")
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
