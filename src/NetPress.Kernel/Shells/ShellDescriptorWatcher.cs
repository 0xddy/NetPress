using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Themes;
using NetPress.Themes;

namespace NetPress.Kernel.Shells;

/// <summary>
/// 轮询站点描述的版本号与共享插件/主题包代次：命令行（<c>netpress plugin enable</c>）或其他实例改了描述或增删覆盖包后，
/// 本进程先同步包再按需重建 Shell，保证多节点收敛到完全一致的运行来源与内容版本。
/// </summary>
public sealed class ShellDescriptorWatcher : BackgroundService
{
    private readonly ShellHost _shellHost;
    private readonly IOptions<ShellOptions> _options;
    private readonly ILogger<ShellDescriptorWatcher> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly IShellDescriptorStore? _store;
    private readonly Plugins.IPluginInstaller? _installer;
    private readonly IEnumerable<Packages.IPackageSynchronizer>? _synchronizers;
    private readonly Plugins.IPluginPackageStore? _packages;
    private readonly IThemeCatalog? _themes;

    private string? _lastPluginToken;
    private string? _lastThemeToken;
    private bool _pendingActiveReload;

    /// <summary>创建站点描述轮询服务（兼容既有调用方签名）。</summary>
    public ShellDescriptorWatcher(
        ShellHost shellHost,
        IOptions<ShellOptions> options,
        ILogger<ShellDescriptorWatcher> logger,
        TimeProvider timeProvider,
        IShellDescriptorStore? store = null,
        Plugins.IPluginInstaller? installer = null,
        IEnumerable<Packages.IPackageSynchronizer>? synchronizers = null,
        Plugins.IPluginPackageStore? packages = null)
        : this(shellHost, options, logger, timeProvider, store, installer, synchronizers, packages, themes: null)
    {
    }

    /// <summary>创建站点描述轮询服务，同时注入主题目录以识别当前活跃主题链的包变更。</summary>
    [ActivatorUtilitiesConstructor]
    public ShellDescriptorWatcher(
        ShellHost shellHost,
        IOptions<ShellOptions> options,
        ILogger<ShellDescriptorWatcher> logger,
        TimeProvider timeProvider,
        IShellDescriptorStore? store,
        Plugins.IPluginInstaller? installer,
        IEnumerable<Packages.IPackageSynchronizer>? synchronizers,
        Plugins.IPluginPackageStore? packages,
        IThemeCatalog? themes)
    {
        ArgumentNullException.ThrowIfNull(shellHost);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _shellHost = shellHost;
        _options = options;
        _logger = logger;
        _timeProvider = timeProvider;
        _store = store;
        _installer = installer;
        _synchronizers = synchronizers;
        _packages = packages;
        _themes = themes;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = _options.Value.DescriptorPollInterval;
        if (_store is null || interval <= TimeSpan.Zero)
        {
            return;
        }

        using var timer = new PeriodicTimer(interval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await CheckAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>检查一次：站点描述版本号变大或共享包内容/代次变化时同步包并按需重建，直到确认新运行态加载完毕才推进修订令牌。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功触发并完成了 Shell 重建。</returns>
    public async Task<bool> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (_store is null || !_shellHost.IsReady)
        {
            return false;
        }

        try
        {
            var expectedShell = _shellHost.Current;
            var version = await _store.GetVersionAsync(cancellationToken);
            var descriptorChanged = version is { } latest && latest > expectedShell.Descriptor.Version;

            string? pluginToken = null;
            var pluginsChanged = false;
            var hadPluginToken = _lastPluginToken is not null;
            if (_packages is Plugins.IPluginPackageSyncHistory pluginHistory)
            {
                pluginToken = await pluginHistory.GetPluginGenerationTokenAsync(cancellationToken);
                pluginsChanged = pluginToken is not null && !string.Equals(pluginToken, _lastPluginToken, StringComparison.Ordinal);
            }

            string? themeToken = null;
            var themesChanged = false;
            var hadThemeToken = _lastThemeToken is not null;
            if (_packages is IThemePackageSyncHistory themeHistory)
            {
                themeToken = await themeHistory.GetThemeGenerationTokenAsync(cancellationToken);
                themesChanged = themeToken is not null && !string.Equals(themeToken, _lastThemeToken, StringComparison.Ordinal);
            }

            if (!descriptorChanged && !pluginsChanged && !themesChanged && !_pendingActiveReload)
            {
                return false;
            }

            // 多实例：别的节点可能装了新包或移除了覆盖包，先把本地目录同步收敛再重建
            var (synced, syncSucceeded) = await PackageSync.RunDetailedAsync(_installer, _synchronizers, _logger, cancellationToken);

            if (descriptorChanged)
            {
                var descriptor = await _store.LoadAsync(cancellationToken);
                if (descriptor is null)
                {
                    return false;
                }

                ShellLog.DescriptorChanged(_logger, expectedShell.Descriptor.Version, descriptor.Version);
                var result = await _shellHost.RefreshAsync(descriptor, cancellationToken);
                if (result.Succeeded)
                {
                    _pendingActiveReload = false;
                    if (syncSucceeded)
                    {
                        AdvanceTokens(pluginToken, themeToken);
                    }
                }

                return result.Succeeded;
            }

            var activePluginIds = expectedShell.Descriptor.Plugins.Select(static p => p.Id).ToHashSet(StringComparer.Ordinal);
            var activeThemeIds = ResolveActiveThemeIds(expectedShell.Descriptor.Theme);
            var affectsActive = synced.Any(item => MatchesActivePackage(item, activePluginIds, activeThemeIds));
            var postInitTokenChangedOnSharedOrUnchangedDisk =
                synced.Count == 0 && ((pluginsChanged && hadPluginToken) || (themesChanged && hadThemeToken));

            if (affectsActive || _pendingActiveReload || postInitTokenChangedOnSharedOrUnchangedDisk)
            {
                if (expectedShell.IsSafeMode)
                {
                    if (syncSucceeded)
                    {
                        AdvanceTokens(pluginToken, themeToken);
                    }

                    return false;
                }

                _pendingActiveReload = true;
                var result = await _shellHost.ReloadIfCurrentAsync(expectedShell, cancellationToken);
                var converged = result.Succeeded && !result.Skipped;
                if (converged && syncSucceeded)
                {
                    _pendingActiveReload = false;
                    AdvanceTokens(pluginToken, themeToken);
                }

                return converged;
            }

            if (syncSucceeded)
            {
                AdvanceTokens(pluginToken, themeToken);
            }

            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShellLog.DescriptorPollFailed(_logger, ex.Message);
            return false;
        }
    }

    private void AdvanceTokens(string? pluginToken, string? themeToken)
    {
        if (pluginToken is not null)
        {
            _lastPluginToken = pluginToken;
        }

        if (themeToken is not null)
        {
            _lastThemeToken = themeToken;
        }
    }

    private HashSet<string> ResolveActiveThemeIds(string? activeTheme)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(activeTheme))
        {
            return ids;
        }

        ids.Add(activeTheme);
        if (_themes is not null)
        {
            foreach (var manifest in ThemeChains.Resolve(_themes, activeTheme))
            {
                ids.Add(manifest.Id);
            }
        }

        return ids;
    }

    private static bool MatchesActivePackage(string item, HashSet<string> activePluginIds, HashSet<string> activeThemeIds)
    {
        var trimmed = item.StartsWith('-') ? item[1..] : item;
        var at = trimmed.IndexOf('@', StringComparison.Ordinal);
        var id = at > 0 ? trimmed[..at] : trimmed;
        return activePluginIds.Contains(id) || activeThemeIds.Contains(id);
    }
}
