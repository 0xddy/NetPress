using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Plugins;
using NetPress.Shells;
using NetPress.Themes;
using NetPress.Theming.Assemblies;
using NuGet.Versioning;

namespace NetPress.Theming.Packages;

/// <summary>
/// <see cref="IThemeInstaller"/> 的实现（宿主单例，写变更统一由 <see cref="SiteMutationLock"/> 串行协调，
/// <c>.pending/</c> 暂存与本地目录指针切换使用互不嵌套的内部叶锁）：落盘、取包、签名、程序集审计与解包走内核的 <see cref="PackagePipeline"/>（配置读 <c>Plugins:*</c>），
/// 主题专有的是清单（<c>theme.json</c> 在包根或唯一顶级目录下）、保留 ID、父主题与必需插件的提示、同 ID 已装时的暂存（<c>{InstallRoot}/.pending/</c>，两小时过期），
/// 以及按版本分目录 + <c>current</c> 指针的换上方式：新版本解到 <c>{id}/{version}_{sha8}/</c>，原子改指针；当前主题链上的主题再重建 Shell（描述版本 + 1，其他节点跟着同步、重建），
/// 提交前失败把指针与共享存储换回去。旧版本目录等用它的旧 Shell 回收（<see cref="ThemeShellLease"/>）后再在写锁下复核指针并卸载程序集上下文。
/// </summary>
public sealed class ThemeInstaller : IThemeInstaller, ILockedPackageSynchronizer, IDisposable
{
    /// <summary>安装根里暂存「已存在、待确认替换」的包的目录名（点开头：目录扫描都跳过它）。</summary>
    public const string PendingDirectoryName = ".pending";

    /// <summary>暂存的包多久过期（WordPress「原上传文件已过期」）。</summary>
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromHours(2);

    /// <summary>
    /// ID 目录（包内文件无法写入）记录共享安装的唯一标识与已确认包的 SHA-256。
    /// 旧版只含版本目录名，不能作为卸载证据，正向同步时才升级。
    /// </summary>
    public const string StoredMarkerFileName = ".stored";

    private const int MaxThemeChainDepth = 16;

    // 换 current 指针时的重试：别的线程正读着指针文件时覆盖移动可能失败（Windows 的共享冲突），一般几毫秒就让开
    private const int PointerAttempts = 10;
    private static readonly TimeSpan PointerRetryDelay = TimeSpan.FromMilliseconds(50);

    // 后台与 REST 用作路径段的字面量（/admin/themes/current/…、DELETE /admin/themes/preview……）：主题 ID 不能是它们
    private static readonly HashSet<string> ReservedIds = new(StringComparer.Ordinal) { "current", "preview", "add", "install", "installed", "search", "updates" };

    // Force 也越不过的错误：签名、哈希、保留 ID、已存在、带程序集但无权
    private static readonly HashSet<string> NotForceable = new(StringComparer.Ordinal) { "signature", "hash", "reserved-id", "exists", "assembly-not-allowed" };

    private readonly ThemeDirectory _directory;
    private readonly ThemeAssemblyLoader _loader;
    private readonly PackagePipeline _pipeline;
    private readonly ShellHost _shells;
    private readonly IPluginCatalog _plugins;
    private readonly IOptions<PluginOptions> _pluginOptions;
    private readonly IOptions<ShellOptions> _shellOptions;
    private readonly TimeProvider _time;
    private readonly ILogger<ThemeInstaller> _logger;
    private readonly IEnumerable<IThemeDataEraser> _erasers;
    private readonly IShellDescriptorStore? _descriptors;
    private readonly IPluginPackageStore? _packages;
    private readonly SiteMutationLock _mutationLock;
    private readonly bool _ownsMutationLock;

    private readonly SemaphoreSlim _pendingGate = new(1, 1);
    private readonly SemaphoreSlim _localGate = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<string, PluginUpdateInfo> _available = new(StringComparer.Ordinal);
    private int _cleaned;
    private int _disposed;

    /// <summary>创建主题包安装器（兼容既有 12 参签名）。</summary>
    public ThemeInstaller(
        ThemeDirectory directory,
        ThemeAssemblyLoader loader,
        PackagePipeline pipeline,
        ShellHost shells,
        IPluginCatalog plugins,
        IOptions<PluginOptions> pluginOptions,
        IOptions<ShellOptions> shellOptions,
        TimeProvider time,
        ILogger<ThemeInstaller> logger,
        IEnumerable<IThemeDataEraser> erasers,
        IShellDescriptorStore? descriptors = null,
        IPluginPackageStore? packages = null)
        : this(directory, loader, pipeline, shells, plugins, pluginOptions, shellOptions, time, logger, erasers, descriptors, packages, mutationLock: null, ownsMutationLock: true)
    {
    }

    /// <summary>创建主题包安装器并接入宿主单站点写锁。</summary>
    [ActivatorUtilitiesConstructor]
    public ThemeInstaller(
        ThemeDirectory directory,
        ThemeAssemblyLoader loader,
        PackagePipeline pipeline,
        ShellHost shells,
        IPluginCatalog plugins,
        IOptions<PluginOptions> pluginOptions,
        IOptions<ShellOptions> shellOptions,
        TimeProvider time,
        ILogger<ThemeInstaller> logger,
        IEnumerable<IThemeDataEraser> erasers,
        IShellDescriptorStore? descriptors,
        IPluginPackageStore? packages,
        SiteMutationLock mutationLock)
        : this(directory, loader, pipeline, shells, plugins, pluginOptions, shellOptions, time, logger, erasers, descriptors, packages, mutationLock ?? throw new ArgumentNullException(nameof(mutationLock)), ownsMutationLock: false)
    {
    }

    private ThemeInstaller(
        ThemeDirectory directory,
        ThemeAssemblyLoader loader,
        PackagePipeline pipeline,
        ShellHost shells,
        IPluginCatalog plugins,
        IOptions<PluginOptions> pluginOptions,
        IOptions<ShellOptions> shellOptions,
        TimeProvider time,
        ILogger<ThemeInstaller> logger,
        IEnumerable<IThemeDataEraser> erasers,
        IShellDescriptorStore? descriptors,
        IPluginPackageStore? packages,
        SiteMutationLock? mutationLock,
        bool ownsMutationLock)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(shells);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(pluginOptions);
        ArgumentNullException.ThrowIfNull(shellOptions);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(erasers);
        _directory = directory;
        _loader = loader;
        _pipeline = pipeline;
        _shells = shells;
        _plugins = plugins;
        _pluginOptions = pluginOptions;
        _shellOptions = shellOptions;
        _time = time;
        _logger = logger;
        _erasers = erasers;
        _descriptors = descriptors;
        _packages = packages;
        _mutationLock = mutationLock ?? new SiteMutationLock(new InProcessLock());
        _ownsMutationLock = ownsMutationLock;
    }

    /// <inheritdoc />
    public string? InstallRoot => _directory.InstallRoot;

    /// <inheritdoc />
    public bool CanInstall => _directory.InstallRoot is not null && _pluginOptions.Value.AllowRuntimeInstall;

    /// <inheritdoc />
    public IReadOnlyList<PluginUpdateInfo> Available => [.. _available.Values.OrderBy(static u => u.Id, StringComparer.Ordinal)];

    /// <inheritdoc />
    public async Task<ThemeInstallResult> InstallAsync(Stream package, ThemeInstallOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var install = options ?? new ThemeInstallOptions();
        if (Precheck() is { } refused)
        {
            return refused;
        }

        await PurgePendingAsync(cancellationToken);
        using var spooled = await _pipeline.SpoolAsync(package, install.ExpectedSha256, PackagePipeline.UploadSource, cancellationToken);
        return await InstallSpooledAsync(spooled, install, new InstallRequest(), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ThemeInstallResult> InstallAsync(string packageId, string? version = null, ThemeInstallOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        var install = options ?? new ThemeInstallOptions();
        if (Precheck() is { } refused)
        {
            return refused;
        }

        await PurgePendingAsync(cancellationToken);
        using var spooled = await _pipeline.FetchAsync(packageId, version, install.Source, install.ExpectedSha256, cancellationToken);
        return await InstallSpooledAsync(spooled, install, new InstallRequest(RequiredId: packageId, PackageId: packageId), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ThemeInstallResult> InstallFromUrlAsync(Uri url, ThemeInstallOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        var install = options ?? new ThemeInstallOptions();
        if (Precheck() is { } refused)
        {
            return refused;
        }

        await PurgePendingAsync(cancellationToken);
        using var spooled = await _pipeline.DownloadAsync(url, install.ExpectedSha256, cancellationToken);
        return await InstallSpooledAsync(spooled, install, new InstallRequest(), cancellationToken);
    }

    /// <inheritdoc />
    public Task<ThemeInstallResult> ReplaceAsync(string pendingId, CancellationToken cancellationToken = default) =>
        ReplaceAsync(pendingId, allowAssembly: false, cancellationToken);

    /// <inheritdoc />
    public async Task<ThemeInstallResult> ReplaceAsync(string pendingId, bool allowAssembly, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pendingId);
        if (Precheck() is { } refused)
        {
            return refused;
        }

        var claimed = await ClaimPendingAsync(pendingId, cancellationToken);
        if (claimed is null)
        {
            return Failed("pending-expired", "原上传文件已过期。请返回并重新上传该文件。");
        }

        try
        {
            SpooledPackage spooled;
            await using (var content = new FileStream(claimed.Value.ClaimedPackagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous))
            {
                spooled = await _pipeline.SpoolAsync(content, claimed.Value.Info.Sha256, claimed.Value.Info.Source, cancellationToken);
            }

            using (spooled)
            {
                var info = claimed.Value.Info;
                var install = new ThemeInstallOptions { Replace = true, Force = info.Force, Audit = info.Audit, AllowAssembly = allowAssembly };
                var identity = new ReplaceTargetIdentity(info.ReplacedOrigin, info.ReplacedVersion, info.ReplacedSha256, info.ReplacedGeneration);
                return await InstallSpooledAsync(spooled, install, new InstallRequest(RequiredId: info.RequiredId, PackageId: info.PackageId, ReplaceIdentity: identity), cancellationToken);
            }
        }
        finally
        {
            TryDeleteFile(claimed.Value.ClaimedPackagePath);
            TryDeleteFile(claimed.Value.ClaimedJsonPath);
        }
    }

    /// <inheritdoc />
    public async Task<bool> DiscardAsync(string pendingId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pendingId);
        await _pendingGate.WaitAsync(cancellationToken);
        try
        {
            PurgePendingLocked();
            return DeletePendingLocked(pendingId);
        }
        finally
        {
            _pendingGate.Release();
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take = 20, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return _pipeline.SearchAsync(query, take, PackagePipeline.ThemePackageType, PackagePipeline.ThemeTag, cancellationToken);
    }

    /// <inheritdoc />
    public IReadOnlyList<InstalledPackageInfo> Installed()
    {
        if (_directory.InstallRoot is not { } root || !Directory.Exists(root))
        {
            return [];
        }

        var installed = new List<InstalledPackageInfo>();
        foreach (var themeDirectory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            if (_directory.CurrentDirectory(Path.GetFileName(themeDirectory)) is { } current && _pipeline.ReadMetadata(current) is { } info)
            {
                installed.Add(info);
            }
        }

        return installed;
    }

    /// <inheritdoc />
    public Task<PluginUninstallResult> DeleteAsync(string themeId, bool deleteData = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        if (!_pluginOptions.Value.AllowRuntimeInstall)
        {
            return Task.FromResult(new PluginUninstallResult(false, "不可变部署模式（Plugins:AllowRuntimeInstall=false）：不能删除主题", "immutable"));
        }

        if (_directory.InstallRoot is null)
        {
            return Task.FromResult(new PluginUninstallResult(false, "没有配置主题安装目录（Themes:InstallDirectory）", "install-directory"));
        }

        return _mutationLock.ExecuteAsync(
            "theme-delete",
            (lease, ct) => DeleteCoreLockedAsync(lease, themeId, deleteData, fromSync: false, ct),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PluginUpdateInfo>> CheckAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var info in Installed())
        {
            if (info.PackageId is not { Length: > 0 } packageId || HasNoSource(info) || !SemanticVersion.TryParse(info.Version, out var current))
            {
                continue;
            }

            // 同主题更新：只要比当前高的；当前是正式版就不考虑预发布
            var best = (await _pipeline.VersionsAsync(packageId, cancellationToken))
                .Select(static v => (Info: v, Version: SemanticVersion.TryParse(v.Version, out var parsed) ? parsed : null))
                .Where(c => c.Version is not null && c.Version > current && (current.IsPrerelease || !c.Version.IsPrerelease))
                .OrderByDescending(static c => c.Version)
                .FirstOrDefault();
            if (best.Version is not null)
            {
                _available[info.Id] = new PluginUpdateInfo(info.Id, current, best.Version, best.Info.Source, now);
                found.Add(info.Id);
                ThemingLog.ThemeUpdateAvailable(_logger, info.Id, current, best.Version, best.Info.Source);
            }
        }

        foreach (var stale in _available.Keys.Where(k => !found.Contains(k)).ToList())
        {
            _available.TryRemove(stale, out _);
        }

        return Available;
    }

    /// <inheritdoc />
    public Task<ThemeInstallResult> UpdateAsync(string themeId, string? version = null, CancellationToken cancellationToken = default) =>
        UpdateAsync(themeId, version, null, cancellationToken);

    /// <inheritdoc />
    public async Task<ThemeInstallResult> UpdateAsync(string themeId, string? version, ThemeInstallOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        // 只沿用权限与审计相关的几项：替换总是开着；期望哈希、源名是给「按包 ID 装」的，更新按装的时候的包 ID 去所有源找
        var install = new ThemeInstallOptions { Replace = true, AllowAssembly = options?.AllowAssembly ?? true, Audit = options?.Audit ?? true, Force = options?.Force ?? false };
        if (Precheck() is { } refused)
        {
            return refused;
        }

        var info = Installed().FirstOrDefault(i => i.Id == themeId);
        if (info is null)
        {
            return _directory.FindBundled(themeId) is not null
                ? Failed("not-installed", $"主题 {themeId} 是随部署的，随程序一起升级", themeId)
                : Failed("not-installed", $"没有安装主题 {themeId}", themeId);
        }

        if (PackagePipeline.IsUrlSource(info.Source))
        {
            return Failed("no-source", $"主题 {themeId} 是从地址安装的，没有可以更新的来源：从新版本包的地址再装一次替换它", themeId);
        }

        if (info.PackageId is not { Length: > 0 } packageId || HasNoSource(info))
        {
            return Failed("no-source", $"主题 {themeId} 是上传安装的，没有可以更新的来源：上传新版本的包替换它", themeId);
        }

        var target = options?.UpgradeTarget;
        if (target is not null && (!SemanticVersion.TryParse(info.Version, out var current) || current >= target))
        {
            return Failed("not-newer", "所选版本已不再高于当前版本。", themeId);
        }

        using var spooled = await _pipeline.FetchAsync(packageId, target?.ToNormalizedString() ?? version, target is null ? null : options?.Source, cancellationToken: cancellationToken);
        var result = await InstallSpooledAsync(spooled, install, new InstallRequest(RequiredId: themeId, PackageId: packageId, UpgradeTarget: target), cancellationToken);
        if (result.Succeeded)
        {
            _available.TryRemove(themeId, out _);
        }

        return result;
    }

    /// <summary>
    /// 多实例同步：只认主题 ID 形状的行（插件 ID 带点，主题 ID 不带）；同 ID 取安装时间最新的一行，本地 <c>current</c> 的哈希不同就装上它（替换、不审计、比对哈希、沿用存储里的安装时间）。
    /// 从当前共享库确认同一次安装的明确卸载记录，且当前主题和父链均未使用时，才移除本地副本。
    /// 不重建 Shell：描述轮询随后按新描述重建。
    /// 第一次在 Shell 就绪之前调用时（启动）先清安装根里的残留：没有指针的 ID 目录、不是指针指向的版本目录、过期的暂存。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>装上（或换成存储里那份）的包（<c>id@version</c>）及确认卸载的包。</returns>
    public async Task<IReadOnlyList<string>> SyncAsync(CancellationToken cancellationToken = default) =>
        (await SyncWithStatusAsync(cancellationToken)).Changed;

    /// <inheritdoc />
    public Task<PackageSyncResult> SyncWithStatusAsync(CancellationToken cancellationToken = default) =>
        _mutationLock.ExecuteAsync(
            "theme-sync",
            (lease, ct) => SyncLockedAsync(lease, packageIds: null, ct),
            cancellationToken);

    /// <inheritdoc />
    public async Task<PackageSyncResult> SyncLockedAsync(SiteMutationLease lease, IReadOnlyCollection<string>? packageIds = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lease.ThrowIfInvalid(_mutationLock);

        await CleanupAtStartupAsync(cancellationToken);
        var settings = _pluginOptions.Value;
        if (_packages is null || !settings.SyncPackages || !settings.AllowRuntimeInstall || _directory.InstallRoot is null)
        {
            return PackageSyncResult.Empty;
        }

        var targets = packageIds?.Where(ThemeManifest.IsValidId).ToHashSet(StringComparer.Ordinal);
        if (targets is { Count: 0 })
        {
            return PackageSyncResult.Empty;
        }

        IReadOnlyList<StoredPackageInfo> stored;
        try
        {
            stored = await _packages.ListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThemingLog.ThemePackageStoreFailed(_logger, "*", ex.Message);
            return new PackageSyncResult([], [], [], ex.Message);
        }

        var rows = stored
            .Where(r => ThemeManifest.IsValidId(r.Id) && (targets is null || targets.Contains(r.Id)))
            .GroupBy(static r => r.Id, StringComparer.Ordinal)
            .Select(static g => g.MaxBy(static r => r.InstalledAt)!)
            .ToList();

        var synced = new List<string>();
        var removedIds = new HashSet<string>(StringComparer.Ordinal);
        var failedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (_directory.CurrentDirectory(row.Id) is { } current && _pipeline.ReadMetadata(current) is { } local && string.Equals(local.Sha256, row.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                // 存储里就是本地这份：补上「进过共享存储」的标记（标记之前装的、或当时没写成的）
                await MarkStoredAsync(Path.Combine(_directory.InstallRoot!, row.Id), local, observed: true, cancellationToken);
                continue;
            }

            try
            {
                await using var content = await _packages.OpenAsync(row.Id, row.Version, cancellationToken);
                if (content is null)
                {
                    failedIds.Add(row.Id);
                    continue;
                }

                using var spooled = await _pipeline.SpoolAsync(content, row.Sha256, row.Source, cancellationToken);
                // 别的节点已经装过、审过的包：照原样落到本机，带不带程序集当时已经核过
                var install = new ThemeInstallOptions { Replace = true, Audit = false, Force = true, ExpectedSha256 = row.Sha256, AllowAssembly = true };
                var result = await InstallSpooledLockedAsync(lease, spooled, install, new InstallRequest(FromStore: true, InstalledAt: row.InstalledAt), cancellationToken);
                if (result.Succeeded)
                {
                    synced.Add($"{row.Id}@{row.Version}");
                }
                else
                {
                    failedIds.Add(row.Id);
                    ThemingLog.ThemePackageSyncFailed(_logger, row.Id, row.Version, result.Errors.LastOrDefault()?.Message ?? "未知原因");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failedIds.Add(row.Id);
                ThemingLog.ThemePackageSyncFailed(_logger, row.Id, row.Version, ex.Message);
            }
        }

        // 缺行也可能来自换库或备份恢复：保留旧标记、未确认的包以及其他库的安装；对本地缺失或异常的活跃链不贸然清理。
        var keep = rows.Select(static r => r.Id).ToHashSet(StringComparer.Ordinal);
        var (active, ancestors, activeReliable) = await ActiveThemesAsync(includeStored: true, cancellationToken);
        var deleted = 0;
        foreach (var info in Installed())
        {
            if (targets is not null && !targets.Contains(info.Id))
            {
                continue;
            }

            if (keep.Contains(info.Id))
            {
                continue;
            }

            var removal = await CheckRemovalStatusAsync(info, cancellationToken);
            if (removal == RemovalCheckResult.QueryFailed)
            {
                failedIds.Add(info.Id);
                continue;
            }

            if (removal != RemovalCheckResult.ConfirmedRemoved)
            {
                continue;
            }

            if (!activeReliable || active.Contains(info.Id) || ancestors.Contains(info.Id))
            {
                if (!activeReliable)
                {
                    failedIds.Add(info.Id);
                }

                continue;
            }

            var deleteResult = await DeleteCoreLockedAsync(lease, info.Id, deleteData: false, fromSync: true, cancellationToken);
            if (deleteResult.Succeeded)
            {
                deleted++;
                synced.Add($"-{info.Id}");
                removedIds.Add(info.Id);
            }
            else if (deleteResult.Code == "locked")
            {
                // 已在共享存储确认卸载且本机不活跃：即使本地文件暂时被占延后清理，也立刻对交互启用排除该幽灵包。
                removedIds.Add(info.Id);
            }
        }

        if (synced.Count > 0 || deleted > 0)
        {
            ThemingLog.ThemePackagesSynced(_logger, synced.Count, deleted);
        }

        return new PackageSyncResult(synced, [.. removedIds], [.. failedIds]);
    }

    /// <summary>停掉后台的旧目录善后（留到下次启动时清）。宿主容器会按每个登记（具体类型、接口、同步器）各释放一次，所以可重入。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stopping.Cancel();
        _stopping.Dispose();
        _pendingGate.Dispose();
        _localGate.Dispose();
        if (_ownsMutationLock)
        {
            _mutationLock.Dispose();
        }
    }

    /// <summary>版本目录名：<c>{规范化版本}_{SHA-256 前 8 位}</c>（同版本不同内容的包各占一个目录，资源地址也跟着变）。</summary>
    /// <param name="version">版本。</param>
    /// <param name="sha256">包的 SHA-256。</param>
    /// <returns>目录名。</returns>
    public static string VersionDirectoryName(SemanticVersion version, string sha256)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        return $"{version.ToNormalizedString()}_{sha256[..Math.Min(8, sha256.Length)].ToLowerInvariant()}";
    }

    /// <summary>上传的与从地址装的：没有源可以查更新。</summary>
    private static bool HasNoSource(InstalledPackageInfo info) =>
        string.Equals(info.Source, PackagePipeline.UploadSource, StringComparison.OrdinalIgnoreCase) || PackagePipeline.IsUrlSource(info.Source);

    private static ThemePackageHeader Header(ThemeManifest manifest) =>
        new(manifest.Id, string.IsNullOrWhiteSpace(manifest.Name) ? manifest.Id : manifest.Name, manifest.Version, manifest.Author, manifest.Parent, manifest.Requires.NetPress, manifest.Requires.Plugins, manifest.Assembly is not null);

    private static ThemeInstallResult Failed(string code, string message, string? id = null, SemanticVersion? version = null, string? sha256 = null, IReadOnlyList<PluginAuditFinding>? findings = null) =>
        new(false, ThemeInstallOutcome.Failed, id, version, null, sha256, null, [.. findings ?? [], new PluginAuditFinding(PluginAuditSeverity.Error, code, message)]);

    /// <summary><c>theme.json</c> 所在的前缀：包根为空串，唯一顶级目录为 <c>{目录}/</c>；都没有为 <see langword="null"/>。</summary>
    private static string? FindManifestPrefix(IReadOnlyList<string> entries)
    {
        var names = entries.Where(static e => !PackagePipeline.IsSkipped(e)).ToList();
        if (names.Contains(ThemeDirectory.ManifestFileName, StringComparer.OrdinalIgnoreCase))
        {
            return "";
        }

        return PackagePipeline.FindTopFolder(entries) is { } top && names.Contains(top + ThemeDirectory.ManifestFileName, StringComparer.OrdinalIgnoreCase) ? top : null;
    }

    /// <summary>条目解开后在主题目录里的相对路径（剥掉顶级目录、<c>lib/{tfm}/</c> 平铺，别的 <c>lib/</c> 不解），与 <see cref="PackagePipeline.ExtractAsync"/> 一致。</summary>
    private static string? MapEntry(string entry, string strip, string? libPrefix)
    {
        if (PackagePipeline.IsSkipped(entry) || !entry.StartsWith(strip, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var name = entry[strip.Length..];
        if (name.Length == 0 || PackagePipeline.IsSkipped(name))
        {
            return null;
        }

        if (libPrefix is not null && name.StartsWith("lib/", StringComparison.OrdinalIgnoreCase))
        {
            return name.StartsWith(libPrefix, StringComparison.OrdinalIgnoreCase) ? name[libPrefix.Length..] : null;
        }

        return name;
    }

    /// <summary>不可变部署与安装根的前置检查；通过返回 <see langword="null"/>。</summary>
    private ThemeInstallResult? Precheck()
    {
        if (!_pluginOptions.Value.AllowRuntimeInstall)
        {
            return Failed("runtime-install-disabled", "不可变部署模式（Plugins:AllowRuntimeInstall=false）：不能安装、替换或更新主题，只能换镜像或程序目录");
        }

        return _directory.InstallRoot is null ? Failed("install-directory", "没有配置主题安装目录（Themes:InstallDirectory）") : null;
    }

    private async Task<ThemeInstallResult> InstallSpooledAsync(SpooledPackage spooled, ThemeInstallOptions install, InstallRequest request, CancellationToken cancellationToken)
    {
        if (spooled.Error is { } error)
        {
            return Failed(error.Code, error.Message, sha256: spooled.Sha256);
        }

        var file = spooled.FilePath;
        var sha256 = spooled.Sha256!;

        // 1. 布局与清单：theme.json 在包根，或在唯一一层顶级目录下（WordPress 式的 zip）
        IReadOnlyList<string> entries;
        string? json;
        string strip;
        try
        {
            entries = PackagePipeline.ListEntries(file);
            if (FindManifestPrefix(entries) is not { } prefix)
            {
                return Failed("layout", $"无法安装这个包。主题缺少 {ThemeDirectory.ManifestFileName}（放在包的根目录，或唯一的顶级目录里）。", sha256: sha256);
            }

            strip = prefix;
            json = await PackagePipeline.ReadEntryTextAsync(file, strip + ThemeDirectory.ManifestFileName, cancellationToken);
        }
        catch (InvalidDataException ex)
        {
            return Failed("layout", "存档不兼容。" + ex.Message, sha256: sha256);
        }

        ThemeManifest manifest;
        try
        {
            manifest = ThemeManifest.Parse(json ?? "");
        }
        catch (PluginManifestException ex)
        {
            return Failed("manifest", "主题清单不合法：" + string.Join("", ex.Errors), sha256: sha256);
        }

        var id = manifest.Id;
        var version = SemanticVersion.Parse(manifest.Version);

        // 2. 程序集：清单写的 assembly 解开后必须在；nupkg 的 lib/{tfm}/ 平铺到主题根（assembly 只写文件名时）
        string? libPrefix = null;
        var assemblyEntries = new List<string>();
        string? mainAssembly = null;
        if (manifest.Assembly is { } assembly)
        {
            var declared = assembly.Replace('\\', '/');
            mainAssembly = Path.GetFileName(declared);
            var stripped = entries.Where(e => e.StartsWith(strip, StringComparison.OrdinalIgnoreCase)).Select(e => e[strip.Length..]).ToList();
            if (!declared.Contains('/', StringComparison.Ordinal) && !stripped.Contains(declared, StringComparer.OrdinalIgnoreCase))
            {
                libPrefix = PackagePipeline.FindLibPrefix(stripped, declared);
            }

            if (!entries.Any(e => string.Equals(MapEntry(e, strip, libPrefix), declared, StringComparison.OrdinalIgnoreCase)))
            {
                return Failed("layout", $"包里没有清单写的程序集 {assembly}（主题目录里的相对路径；nupkg 放在 lib/{{tfm}}/ 下、assembly 只写文件名）", id, version, sha256)
                    with
                { Uploaded = Header(manifest) };
            }

            assemblyEntries.AddRange(entries.Where(e => e.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && MapEntry(e, strip, libPrefix) is not null));
        }

        // 3. 签名（没有 nuspec 的 zip 按没签名处理：要求签名时被拒）
        var preFindings = new List<PluginAuditFinding>();
        var signature = await _pipeline.VerifySignatureAsync(file, preFindings, cancellationToken);
        if (preFindings.Any(static f => f.Severity == PluginAuditSeverity.Error && f.Code == "signature"))
        {
            return new ThemeInstallResult(false, ThemeInstallOutcome.Failed, id, version, null, sha256, signature, preFindings) { Uploaded = Header(manifest) };
        }

        var nuspec = await PackagePipeline.ReadNuspecAsync(file, cancellationToken);
        var prepared = new PreparedThemePackage(file, sha256, manifest, version, strip, libPrefix, assemblyEntries, mainAssembly, signature, nuspec, preFindings);

        return await _mutationLock.ExecuteAsync(
            "theme-install",
            (lease, ct) => CommitPreparedLockedAsync(lease, spooled, prepared, install, request, ct),
            cancellationToken);
    }

    private Task<ThemeInstallResult> InstallSpooledLockedAsync(SiteMutationLease lease, SpooledPackage spooled, ThemeInstallOptions install, InstallRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lease.ThrowIfInvalid(_mutationLock);
        if (spooled.Error is { } error)
        {
            return Task.FromResult(Failed(error.Code, error.Message, sha256: spooled.Sha256));
        }

        return ParseAndCommitLockedAsync(lease, spooled, install, request, cancellationToken);
    }

    private async Task<ThemeInstallResult> ParseAndCommitLockedAsync(SiteMutationLease lease, SpooledPackage spooled, ThemeInstallOptions install, InstallRequest request, CancellationToken cancellationToken)
    {
        var file = spooled.FilePath;
        var sha256 = spooled.Sha256!;
        IReadOnlyList<string> entries;
        string? json;
        string strip;
        try
        {
            entries = PackagePipeline.ListEntries(file);
            if (FindManifestPrefix(entries) is not { } prefix)
            {
                return Failed("layout", $"无法安装这个包。主题缺少 {ThemeDirectory.ManifestFileName}（放在包的根目录，或唯一的顶级目录里）。", sha256: sha256);
            }

            strip = prefix;
            json = await PackagePipeline.ReadEntryTextAsync(file, strip + ThemeDirectory.ManifestFileName, cancellationToken);
        }
        catch (InvalidDataException ex)
        {
            return Failed("layout", "存档不兼容。" + ex.Message, sha256: sha256);
        }

        ThemeManifest manifest;
        try
        {
            manifest = ThemeManifest.Parse(json ?? "");
        }
        catch (PluginManifestException ex)
        {
            return Failed("manifest", "主题清单不合法：" + string.Join("", ex.Errors), sha256: sha256);
        }

        var id = manifest.Id;
        var version = SemanticVersion.Parse(manifest.Version);
        string? libPrefix = null;
        var assemblyEntries = new List<string>();
        string? mainAssembly = null;
        if (manifest.Assembly is { } assembly)
        {
            var declared = assembly.Replace('\\', '/');
            mainAssembly = Path.GetFileName(declared);
            var stripped = entries.Where(e => e.StartsWith(strip, StringComparison.OrdinalIgnoreCase)).Select(e => e[strip.Length..]).ToList();
            if (!declared.Contains('/', StringComparison.Ordinal) && !stripped.Contains(declared, StringComparer.OrdinalIgnoreCase))
            {
                libPrefix = PackagePipeline.FindLibPrefix(stripped, declared);
            }

            if (!entries.Any(e => string.Equals(MapEntry(e, strip, libPrefix), declared, StringComparison.OrdinalIgnoreCase)))
            {
                return Failed("layout", $"包里没有清单写的程序集 {assembly}（主题目录里的相对路径；nupkg 放在 lib/{{tfm}}/ 下、assembly 只写文件名）", id, version, sha256)
                    with
                { Uploaded = Header(manifest) };
            }

            assemblyEntries.AddRange(entries.Where(e => e.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && MapEntry(e, strip, libPrefix) is not null));
        }

        var preFindings = new List<PluginAuditFinding>();
        var signature = await _pipeline.VerifySignatureAsync(file, preFindings, cancellationToken);
        if (preFindings.Any(static f => f.Severity == PluginAuditSeverity.Error && f.Code == "signature"))
        {
            return new ThemeInstallResult(false, ThemeInstallOutcome.Failed, id, version, null, sha256, signature, preFindings) { Uploaded = Header(manifest) };
        }

        var nuspec = await PackagePipeline.ReadNuspecAsync(file, cancellationToken);
        var prepared = new PreparedThemePackage(file, sha256, manifest, version, strip, libPrefix, assemblyEntries, mainAssembly, signature, nuspec, preFindings);
        return await CommitPreparedLockedAsync(lease, spooled, prepared, install, request, cancellationToken);
    }

    private async Task<ThemeInstallResult> CommitPreparedLockedAsync(
        SiteMutationLease lease,
        SpooledPackage spooled,
        PreparedThemePackage prepared,
        ThemeInstallOptions install,
        InstallRequest request,
        CancellationToken cancellationToken)
    {
        var root = _directory.InstallRoot!;
        var file = prepared.File;
        var sha256 = prepared.Sha256;
        var manifest = prepared.Manifest;
        var id = manifest.Id;
        var version = prepared.Version;
        var uploaded = Header(manifest);
        var signature = prepared.Signature;
        var findings = new List<PluginAuditFinding>(prepared.PreFindings);

        if (!request.FromStore && request.ReplaceIdentity is not null && _packages is not null && _pluginOptions.Value.SyncPackages)
        {
            var replaceSync = await SyncLockedAsync(lease, [id], cancellationToken);
            if (!replaceSync.Succeeded)
            {
                return Failed("package-store", $"无法确认共享存储中主题 {id} 的最新状态：{replaceSync.StoreError}", id, version, sha256, findings) with { Uploaded = uploaded };
            }
        }

        var existing = _directory.Find(id);
        var current = existing is null ? null : Header(existing.Manifest);

        if (request.UpgradeTarget is { } expected && (version != expected || existing is null || existing.Origin != ThemeOrigin.Installed || existing.Version >= version))
        {
            return Failed("update-changed", "可用更新已变化，请重新检查更新。", id, version, sha256) with { Uploaded = uploaded, Current = current };
        }

        if (request.ReplaceIdentity is { } expectedReplace)
        {
            if (expectedReplace.Origin is null)
            {
                return Failed("pending-expired", "原上传文件已过期。请返回并重新上传该文件。", id, version, sha256) with { Uploaded = uploaded, Current = current };
            }

            var actual = CaptureTargetIdentity(id, existing);
            if (actual != expectedReplace)
            {
                return Failed("replace-changed", "目标主题自上次确认后已发生变化，请重新上传并确认替换。", id, version, sha256) with { Uploaded = uploaded, Current = current };
            }
        }

        // 4. 审计
        var sharedCopies = new HashSet<string>(StringComparer.Ordinal);
        var hostUnmet = await AuditAsync(file, manifest, version, existing, prepared.Nuspec, request, install, prepared.AssemblyEntries, prepared.MainAssembly, findings, sharedCopies, cancellationToken);

        // 5. 同 ID 已装（或随部署）且没要求替换：暂存，等确认（替换不会被挡住时才暂存）
        var blocking = findings.Where(f => f.Severity == PluginAuditSeverity.Error && (!install.Force || NotForceable.Contains(f.Code))).ToList();
        if (existing is not null && !install.Replace)
        {
            var canReplace = !hostUnmet && blocking.Count == 0;
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "exists", "该主题已安装。"));
            var pendingId = canReplace ? await KeepPendingAsync(spooled, install, request, existing, cancellationToken) : null;
            return new ThemeInstallResult(false, ThemeInstallOutcome.Exists, id, version, null, sha256, signature, findings) { Uploaded = uploaded, Current = current, PendingId = pendingId, CanReplace = canReplace };
        }

        if (blocking.Count > 0)
        {
            return new ThemeInstallResult(false, ThemeInstallOutcome.Failed, id, version, null, sha256, signature, findings) { Uploaded = uploaded, Current = current };
        }

        // 6. 解包到 {id}/{version}_{sha8}/（先解到点开头的暂存目录、写好 install.json 与包副本再整体换上）
        var themeDirectory = Path.Combine(root, id);
        var versionName = VersionDirectoryName(version, sha256);
        var target = Path.Combine(themeDirectory, versionName);
        var previousName = ThemeDirectory.ReadPointer(themeDirectory);
        var previous = previousName is null ? null : Path.Combine(themeDirectory, previousName);
        var outcome = existing is null ? ThemeInstallOutcome.Installed
            : version > existing.Version ? ThemeInstallOutcome.Updated
            : version < existing.Version ? ThemeInstallOutcome.Downgraded
            : ThemeInstallOutcome.Reinstalled;
        var metadata = new InstalledPackageInfo
        {
            Id = id,
            Version = version.ToNormalizedString(),
            Sha256 = sha256,
            InstalledAt = request.InstalledAt ?? _time.GetUtcNow(),
            Source = spooled.Source,
            Signer = signature?.Subject,
            Fingerprint = signature?.Fingerprint,
            PackageId = prepared.Nuspec?.Id ?? request.PackageId,
        };

        if (previousName == versionName && _pipeline.ReadMetadata(target) is { } same && string.Equals(same.Sha256, sha256, StringComparison.OrdinalIgnoreCase))
        {
            var storedSame = request.FromStore;
            if (!storedSame && _packages is not null && _pluginOptions.Value.SyncPackages)
            {
                try
                {
                    await SaveToStoreStrictAsync(spooled, same, cancellationToken);
                    storedSame = true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ThemingLog.ThemePackageStoreFailed(_logger, metadata.Id, ex.Message);
                    return Failed("package-store", $"无法保存主题 {id} 到共享存储：{ex.Message}", id, version, sha256, findings) with { Uploaded = uploaded, Current = current };
                }
            }

            await MarkStoredAsync(themeDirectory, same, storedSame, cancellationToken);
            return new ThemeInstallResult(true, ThemeInstallOutcome.Reinstalled, id, version, target, sha256, signature, findings) { Uploaded = uploaded, Current = current };
        }

        var useSharedStore = !request.FromStore && _packages is not null && _pluginOptions.Value.SyncPackages;
        List<(StoredPackageInfo Info, byte[] Bytes)>? storeBackup = null;
        if (useSharedStore)
        {
            var backupResult = await CaptureStoreBackupAsync(id, cancellationToken);
            if (!backupResult.Succeeded)
            {
                return Failed("package-store", $"无法读取共享存储中主题 {id} 的现有包状态：{backupResult.Error}", id, version, sha256, findings) with { Uploaded = uploaded, Current = current };
            }

            storeBackup = backupResult.Entries;
        }

        // 用这个主题的：本进程当前主题链（要重建 Shell）、库里描述的主题链（命令行、Shell 还没起来的进程：别的进程在用）、
        // 以它为父主题的子主题的预览（要丢掉）；换指针之前算，换了以后链就变了
        var isSafeMode = _shells.IsReady && _shells.Current.IsSafeMode;
        var serving = _shells.IsReady && !isSafeMode ? _directory.ChainIds(_shells.Current.Descriptor.Theme) : [];
        var inChain = serving.Contains(id, StringComparer.Ordinal);
        var (storedDescriptor, storedLoadError) = await TryLoadStoredDescriptorAsync(cancellationToken);
        if (storedLoadError is not null && !request.FromStore)
        {
            return Failed("descriptor-store", $"无法读取站点描述：{storedLoadError}", id, version, sha256, findings) with { Uploaded = uploaded, Current = current };
        }

        var inStoredChain = storedDescriptor is not null && _directory.ChainIds(storedDescriptor.Theme).Contains(id, StringComparer.Ordinal);
        var children = ChildrenOf(id);

        var extracted = await _pipeline.ExtractAsync(file, target, new PackageExtractOptions { StripPrefix = prepared.Strip.Length > 0 ? prepared.Strip : null, LibPrefix = prepared.LibPrefix, Excluded = sharedCopies, Metadata = metadata }, cancellationToken);
        if (!extracted.Succeeded)
        {
            return new ThemeInstallResult(false, ThemeInstallOutcome.Failed, id, version, null, sha256, signature, [.. findings, extracted.Error!]) { Uploaded = uploaded, Current = current };
        }

        // 7. 原子换指针（别的请求正读着指针时换不上就重试；始终换不上就不装：删掉新目录，旧版本照常）；
        // 多实例同步写共享存储：写入失败必须在切换前立即回滚指针与本地目录，避免节点分裂。
        if (await TryWritePointerAsync(themeDirectory, versionName) is { } locked)
        {
            _pipeline.TryDeleteDirectory(target);
            var message = $"无法换上主题 {id} 的新版本：{themeDirectory} 里的 {ThemeDirectory.CurrentFileName} 指针正被占用（{locked}），请稍后重试。";
            return new ThemeInstallResult(false, ThemeInstallOutcome.Failed, id, version, null, sha256, signature, [.. findings, new PluginAuditFinding(PluginAuditSeverity.Error, "locked", message)]) { Uploaded = uploaded, Current = current };
        }

        var observedInStore = request.FromStore;
        if (useSharedStore)
        {
            try
            {
                await SaveToStoreStrictAsync(spooled, metadata, cancellationToken);
                observedInStore = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ThemingLog.ThemePackageStoreFailed(_logger, id, ex.Message);
                try
                {
                    if (await RestorePointerAsync(themeDirectory, previousName, target) is { } stuck)
                    {
                        ThemingLog.ThemePointerRestoreFailed(_logger, id, previousName ?? "（随部署的版本）", stuck);
                    }
                }
                finally
                {
                    await RestoreStoreFromBackupAsync(id, metadata.Version, storeBackup, previous, CancellationToken.None);
                }

                return Failed("package-store", $"无法保存主题 {id} 到共享存储：{ex.Message}", id, version, sha256, findings) with { Uploaded = uploaded, Current = current };
            }
        }

        await MarkStoredAsync(themeDirectory, metadata, observedInStore, cancellationToken);

        ShellChangeResult? change = null;
        if (isSafeMode && inStoredChain && !request.FromStore)
        {
            // 安全模式下绝不拿降级运行时（仅内置插件）的 Current.Descriptor 加一保存；基于持久化目标描述核对并通知各节点按完整链收敛。
            var (safeFailure, safeChange) = await BumpStoredForSafeModeAsync(storedDescriptor!, findings, cancellationToken);
            change = safeChange;
            if (safeFailure is not null)
            {
                await RollbackPrePublishAsync(themeDirectory, id, metadata.Version, previousName, previous, target, storeBackup);
                return new ThemeInstallResult(false, ThemeInstallOutcome.Failed, id, version, null, sha256, signature, [.. findings, safeFailure]) { Uploaded = uploaded, Current = current, Shell = change };
            }

            ScheduleCleanup(id, previous, target, TryLease()?.Released, untilReleased: true);
        }
        else if (inChain && !request.FromStore && _shells.IsReady)
        {
            var (rebuiltChange, rebuiltFailure, rebuiltLease) = await RebuildSafelyAsync(id, target, findings, cancellationToken);
            change = rebuiltChange;
            if (rebuiltFailure is not null)
            {
                if (IsTargetPublished(id, target))
                {
                    // 已越过交换发布点：不得回滚已经服务的新目录，如实报告善后异常。
                    return new ThemeInstallResult(false, ThemeInstallOutcome.Failed, id, version, target, sha256, signature, [.. findings, rebuiltFailure]) { Uploaded = uploaded, Current = current, Shell = change };
                }

                await RollbackPrePublishAsync(themeDirectory, id, metadata.Version, previousName, previous, target, storeBackup);
                ThemingLog.ThemeInstallRolledBack(_logger, id, metadata.Version, rebuiltFailure.Message);
                return new ThemeInstallResult(false, ThemeInstallOutcome.Failed, id, version, null, sha256, signature, [.. findings, rebuiltFailure]) { Uploaded = uploaded, Current = current, Shell = change };
            }

            ScheduleCleanup(id, previous, target, rebuiltLease?.Released, untilReleased: false);
        }
        else if (inChain)
        {
            // 同步：描述轮询随后按新描述重建，当前 Shell 回收前旧目录一直要用
            ScheduleCleanup(id, previous, target, TryLease()?.Released, untilReleased: true);
        }
        else if (inStoredChain && !request.FromStore)
        {
            // 本进程没在用它，站点在用（命令行装、或本节点的 Shell 落后）：描述版本 + 1，各节点（含同一安装根上的宿主）同步并重建
            change = await BumpStoredAsync(storedDescriptor!);
            ScheduleCleanup(id, previous, target, null, untilReleased: false);
        }
        else
        {
            _shells.DropPreviews(id);
            foreach (var child in children)
            {
                _shells.DropPreviews(child);
            }

            ScheduleCleanup(id, previous, target, null, untilReleased: false);
        }

        var warnings = findings.Count(static f => f.Severity == PluginAuditSeverity.Warning);
        ThemingLog.ThemeInstalled(_logger, id, metadata.Version, outcome, spooled.Source, warnings);
        return new ThemeInstallResult(true, outcome, id, version, target, sha256, signature, findings) { Uploaded = uploaded, Current = current, Shell = change };
    }

    private async Task RollbackPrePublishAsync(
        string themeDirectory,
        string id,
        string failedVersion,
        string? previousName,
        string? previous,
        string target,
        IReadOnlyList<(StoredPackageInfo Info, byte[] Bytes)>? storeBackup)
    {
        try
        {
            if (await RestorePointerAsync(themeDirectory, previousName, target) is { } stuck)
            {
                ThemingLog.ThemePointerRestoreFailed(_logger, id, previousName ?? "（随部署的版本）", stuck);
            }
            else
            {
                _loader.Release(id, previous ?? _directory.Find(id)?.Directory);
            }
        }
        finally
        {
            await RestoreStoreFromBackupAsync(id, failedVersion, storeBackup, previous, CancellationToken.None);
        }
    }

    private bool IsTargetPublished(string themeId, string target) =>
        _shells.IsReady
        && !_shells.Current.IsSafeMode
        && _shells.Current.Registries.Get<ThemeExtensionRegistry>().Chain
            .Any(theme => theme.Id == themeId && string.Equals(theme.Directory, target, StringComparison.Ordinal));

    private async Task<(ShellChangeResult? Change, PluginAuditFinding? Failure, ThemeShellLease? Lease)> RebuildSafelyAsync(
        string themeId,
        string target,
        List<PluginAuditFinding> findings,
        CancellationToken cancellationToken)
    {
        try
        {
            return await RebuildAsync(themeId, target, findings, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (null, new PluginAuditFinding(PluginAuditSeverity.Error, "cancelled", $"主题 {themeId} 升级被取消。"), null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (null, new PluginAuditFinding(PluginAuditSeverity.Error, "build-failed", $"主题 {themeId} 升级重建时出现异常：{ex.Message}"), null);
        }
    }

    private async Task<(PluginAuditFinding? Failure, ShellChangeResult? Change)> BumpStoredForSafeModeAsync(
        ShellDescriptor stored,
        List<PluginAuditFinding> findings,
        CancellationToken cancellationToken)
    {
        if (stored.Theme is { Length: > 0 } activeTheme)
        {
            await _plugins.RefreshAsync(cancellationToken);
            var resolution = ThemeRequirementResolver.Resolve(stored, activeTheme, _directory, _plugins, enablePlugins: false);
            var structural = resolution.Missing.Where(static m => m.Code is "theme-missing" or "parent-missing" or "parent-cycle").ToList();
            if (structural.Count > 0)
            {
                var message = "主题升级失败。" + string.Concat(structural.Select(static m => m.Message));
                var unmet = new ShellChangeResult(ShellChangeKind.Unmet, stored.Version, message) { Missing = resolution.Missing };
                return (new PluginAuditFinding(PluginAuditSeverity.Error, "unmet", message), unmet);
            }

            foreach (var problem in resolution.Missing)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, problem.Code == "host-version" ? "host-version" : "requires-plugin-missing", problem.Message));
            }
        }

        var next = stored with { Version = stored.Version + 1 };
        try
        {
            await _descriptors!.SaveAsync(next, CancellationToken.None);
            return (null, new ShellChangeResult(ShellChangeKind.Applied, next.Version) { Descriptor = next });
        }
        catch (ShellDescriptorConflictException ex)
        {
            return (new PluginAuditFinding(PluginAuditSeverity.Error, "conflict", $"主题升级失败。站点描述发生冲突：{ex.Message}"), new ShellChangeResult(ShellChangeKind.Conflict, stored.Version, ex.Message));
        }
    }

    /// <summary>主题专有的审计，再走通用的程序集审计；返回 <c>requires.netpress</c> 是否不满足（不满足时界面不给替换）。</summary>
    private async Task<bool> AuditAsync(
        string file,
        ThemeManifest manifest,
        SemanticVersion version,
        ThemeInfo? existing,
        PackageNuspec? nuspec,
        InstallRequest request,
        ThemeInstallOptions install,
        IReadOnlyCollection<string> assemblyEntries,
        string? mainAssembly,
        List<PluginAuditFinding> findings,
        HashSet<string> sharedCopies,
        CancellationToken cancellationToken)
    {
        var id = manifest.Id;
        var name = string.IsNullOrWhiteSpace(manifest.Name) ? id : manifest.Name;
        if (ReservedIds.Contains(id))
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "reserved-id", $"主题 ID「{id}」是保留字（{string.Join("、", ReservedIds)} 用作后台与接口的路径），换一个 ID。"));
        }

        if (request.RequiredId is { } required && !string.Equals(required, id, StringComparison.OrdinalIgnoreCase))
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "package-mismatch", $"包 {required} 里的主题是 {id}：从源装主题时包 ID 就是主题 ID。"));
        }

        if (nuspec is not null && (!string.Equals(nuspec.Id, id, StringComparison.OrdinalIgnoreCase) || !string.Equals(nuspec.Version, version.ToNormalizedString(), StringComparison.OrdinalIgnoreCase)))
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "package-mismatch", $"包的 nuspec（{nuspec.Id} {nuspec.Version}）与 theme.json（{id} {manifest.Version}）不一致。"));
        }

        var hostUnmet = manifest.Requires.NetPress is { Length: > 0 } constraint && VersionConstraint.TryParse(constraint, out var range) && !VersionConstraint.Satisfies(range, NetPressVersion.Current);
        if (hostUnmet && install.Audit)
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "host-version", $"当前 NetPress 版本（{NetPressVersion.Current}）未能达到 {name} 的最低版本要求。此主题需要 NetPress {manifest.Requires.NetPress}。"));
        }

        if (manifest.Assembly is not null && !install.AllowAssembly)
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "assembly-not-allowed", "包里带程序集（等于在站点上执行代码）：要有管理插件的权限（site:plugins）才能安装。"));
        }

        if (manifest.Assembly is not null && install.Audit)
        {
            await _pipeline.AuditAssembliesAsync(file, assemblyEntries, mainAssembly, install.Audit, findings, sharedCopies, cancellationToken);
        }

        if (manifest.Parent is { } parent && _directory.Find(parent) is null)
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "parent-missing", $"缺失父级主题。请安装「{parent}」父级主题。"));
        }

        if (manifest.Requires.Plugins.Count > 0)
        {
            await _plugins.RefreshAsync(cancellationToken);
            foreach (var (pluginId, pluginConstraint) in manifest.Requires.Plugins)
            {
                var candidates = _plugins.Find(pluginId);
                var pluginRange = VersionConstraint.TryParse(pluginConstraint, out var parsed) ? parsed : VersionRange.All;
                if (candidates.Count == 0)
                {
                    findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "requires-plugin-missing", $"{name} 需要插件 {pluginId}，还没有安装：装上它之前不能启用这个主题。"));
                }
                else if (!candidates.Any(c => VersionConstraint.Satisfies(pluginRange, c.Version)))
                {
                    findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "requires-plugin-missing", $"{name} 需要插件 {pluginId}（{pluginConstraint}），已安装的是 {string.Join("、", candidates.Select(static c => c.Version.ToNormalizedString()).Distinct())}。"));
                }
            }
        }

        if (existing is not null && version < existing.Version)
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "downgrade", "您正在上传已安装主题的旧版本。您可以继续安装旧版本，但请务必先备份您的数据库和文件。"));
        }

        if (_directory.FindBundled(id) is { } bundled)
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "shadows-bundled", $"随部署的主题 {bundled.Manifest.Name} {bundled.Manifest.Version} 会被装上的这份遮住；删除装上的这份后，随部署的重新出现。"));
        }

        return hostUnmet;
    }

    /// <summary>
    /// 新版本换上后重建 Shell：按当前描述核对主题链（父主题缺失或成环就不建，算失败），描述版本 + 1，插件不动。
    /// 新版本要的插件没启用只给警告、不替它启用：装主题、更新主题只要 <c>site:plugins</c> 之外的权限，随主题启用插件留给启用主题（<see cref="ShellChanges"/>）。
    /// 构建失败返回失败的发现；保存冲突后仍在使用旧主题目录时同样失败，回滚主题文件。
    /// </summary>
    private async Task<(ShellChangeResult? Change, PluginAuditFinding? Failure, ThemeShellLease? Lease)> RebuildAsync(string themeId, string target, List<PluginAuditFinding> findings, CancellationToken cancellationToken)
    {
        var current = _shells.Current.Descriptor;
        var next = current with { Version = current.Version + 1 };
        if (current.Theme is { Length: > 0 } activeTheme)
        {
            await _plugins.RefreshAsync(cancellationToken);
            var resolution = ThemeRequirementResolver.Resolve(current, activeTheme, _directory, _plugins, enablePlugins: false);
            var structural = resolution.Missing.Where(static m => m.Code is "theme-missing" or "parent-missing" or "parent-cycle").ToList();
            if (structural.Count > 0)
            {
                var message = "主题升级失败。" + string.Concat(structural.Select(static m => m.Message));
                var unmet = new ShellChangeResult(ShellChangeKind.Unmet, current.Version, message) { Missing = resolution.Missing };
                return (unmet, new PluginAuditFinding(PluginAuditSeverity.Error, "unmet", message), null);
            }

            // 必需插件没装、版本不符或没启用：Shell 照样建得起来，只提示（启用这个主题时会被挡住，或由有权限的人一并启用）
            foreach (var problem in resolution.Missing)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, problem.Code == "host-version" ? "host-version" : "requires-plugin-missing", problem.Message));
            }
        }

        var lease = TryLease();
        var change = await ShellSwitch.ApplyAsync(_shells, _descriptors, next, cancellationToken);
        if (change.Kind == ShellChangeKind.BuildFailed)
        {
            return (change, new PluginAuditFinding(PluginAuditSeverity.Error, "build-failed", $"主题升级失败。主题 {themeId} 的新版本让 Shell 构建失败（{change.Step}）：{change.Message}"), null);
        }
        if (change.Kind == ShellChangeKind.Conflict && _shells.Current.Registries.Get<ThemeExtensionRegistry>().Chain
                .Any(theme => theme.Id == themeId && !string.Equals(theme.Directory, target, StringComparison.Ordinal)))
        {
            return (change, new PluginAuditFinding(PluginAuditSeverity.Error, "conflict", $"主题升级失败。站点描述发生冲突，当前 Shell 尚未换上新主题：{change.Message}"), null);
        }

        return (change, null, lease);
    }

    /// <summary>
    /// 在站点写锁内删除主题：校验安装存在性（含仅剩共享存储）与活跃父链（同步过时父链，不吞描述读错误）；
    /// <paramref name="deleteData"/> 时拒绝同名随附覆盖包，严格按「数据擦除 → 共享存储删除 → 本地指针拆除 → 善后清理」顺序执行，确保数据清理失败时保留全部包。
    /// </summary>
    private async Task<PluginUninstallResult> DeleteCoreLockedAsync(
        SiteMutationLease lease,
        string themeId,
        bool deleteData,
        bool fromSync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lease.ThrowIfInvalid(_mutationLock);

        if (!ThemeManifest.IsValidId(themeId))
        {
            return new PluginUninstallResult(false, "请求的主题不存在。", "not-installed");
        }

        var root = _directory.InstallRoot!;
        var themeDirectory = Path.Combine(root, themeId);
        var hasLocal = Directory.Exists(themeDirectory) && ThemeDirectory.ReadPointer(themeDirectory) is not null;

        var hasStored = false;
        if (!fromSync && _packages is not null)
        {
            try
            {
                hasStored = (await _packages.ListAsync(cancellationToken)).Any(p => p.Id == themeId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ThemingLog.ThemePackageStoreFailed(_logger, themeId, ex.Message);
                return new PluginUninstallResult(false, $"无法读取共享主题包存储：{ex.Message}", "package-store");
            }
        }

        if (!hasLocal && !hasStored)
        {
            return _directory.FindBundled(themeId) is not null
                ? new PluginUninstallResult(false, $"主题 {themeId} 是随部署的，不能删除", "bundled")
                : new PluginUninstallResult(false, "请求的主题不存在。", "not-installed");
        }

        ShellDescriptor? storedDescriptor = null;
        if (!fromSync && _descriptors is not null)
        {
            try
            {
                storedDescriptor = await _descriptors.LoadAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ThemingLog.ThemePackageStoreFailed(_logger, themeId, ex.Message);
                return new PluginUninstallResult(false, $"无法读取站点描述，已中止删除主题 {themeId}：{ex.Message}", "descriptor-store");
            }

            if (storedDescriptor?.Theme is { Length: > 0 } storedActiveTheme
                && _packages is not null
                && _pluginOptions.Value.SyncPackages)
            {
                var syncError = await SyncActiveThemeChainForDeleteAsync(lease, storedActiveTheme, cancellationToken);
                if (syncError is not null)
                {
                    return new PluginUninstallResult(false, $"无法确认当前站点主题链状态，已中止删除主题 {themeId}：{syncError}", "descriptor-store");
                }
            }
        }

        var (active, ancestors, chainComplete) = await InspectActiveThemesAsync(storedDescriptor, requireCompleteStoredChain: !fromSync, cancellationToken);
        if (!chainComplete)
        {
            return new PluginUninstallResult(false, $"当前活跃主题的父链不完整，无法确认 {themeId} 是否仍被依赖，已中止删除。", "descriptor-store");
        }

        if (active.Contains(themeId))
        {
            return new PluginUninstallResult(false, $"主题 {themeId} 是当前主题：先启用别的主题再删除。", "active");
        }

        if (ancestors.Contains(themeId))
        {
            return new PluginUninstallResult(false, "您不能删除有已启用子主题的主题。", "parent-of-active");
        }

        if (deleteData && _directory.FindBundled(themeId) is not null)
        {
            return new PluginUninstallResult(
                false,
                $"主题 {themeId} 仍存在随部署版本，删除覆盖包时不能删除主题数据",
                "other-versions-installed");
        }

        var children = ChildrenOf(themeId);
        var pointer = Path.Combine(themeDirectory, ThemeDirectory.CurrentFileName);

        if (deleteData)
        {
            foreach (var eraser in _erasers)
            {
                try
                {
                    await eraser.EraseAsync(themeId, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ThemingLog.ThemeEraseFailed(_logger, themeId, ex.Message);
                    return new PluginUninstallResult(
                        false,
                        $"清理主题 {themeId} 的数据失败（数据可能已部分删除），已保留主题包以便排查重试，或改用不删除数据的方式仅移除主题包：{ex.Message}",
                        "cleanup-failed");
                }
            }

            if (!fromSync && _packages is not null && hasStored)
            {
                var storeFailure = await RemoveFromStoreVerifiedAsync(themeId, CancellationToken.None);
                if (storeFailure is not null)
                {
                    return new PluginUninstallResult(
                        false,
                        $"主题 {themeId} 的数据已清理，但从共享主题包存储移除失败（状态待确认）；请改用不删除数据的方式重试仅删包：{storeFailure}",
                        "package-store");
                }
            }

            if (hasLocal)
            {
                if (await DeletePointerLockedAsync(pointer) is { } stuck)
                {
                    return new PluginUninstallResult(
                        false,
                        $"主题 {themeId} 的数据已清理{(hasStored && _packages is not null ? "且共享存储记录已移除" : "")}，但本地指针移除失败（{stuck}）；请稍后改用不删除数据的方式重试仅删包。",
                        "locked");
                }
            }
        }
        else
        {
            var removedStored = false;
            if (!fromSync && _packages is not null && hasStored)
            {
                var storeFailure = await RemoveFromStoreVerifiedAsync(themeId, cancellationToken);
                if (storeFailure is not null)
                {
                    return new PluginUninstallResult(false, $"无法从共享主题包存储移除 {themeId}：{storeFailure}", "package-store");
                }

                removedStored = true;
            }

            if (hasLocal)
            {
                if (await DeletePointerLockedAsync(pointer) is { } stuck)
                {
                    var prefix = removedStored ? "共享主题包已移除，但" : "";
                    return new PluginUninstallResult(false, $"{prefix}无法完全移除主题 {themeId}。{stuck}", "locked");
                }
            }
        }

        if (hasLocal)
        {
            _shells.DropPreviews(themeId);
            foreach (var child in children)
            {
                _shells.DropPreviews(child);
            }

            _loader.Release(themeId);
            if (!_pipeline.TryDeleteDirectory(themeDirectory))
            {
                ThemingLog.ThemeCleanupDeferred(_logger, themeId, themeDirectory, "被占用");
            }
        }

        _available.TryRemove(themeId, out _);
        ThemingLog.ThemeDeleted(_logger, themeId, deleteData);
        return new PluginUninstallResult(true, null);
    }

    private async Task<string?> SyncActiveThemeChainForDeleteAsync(SiteMutationLease lease, string startThemeId, CancellationToken cancellationToken)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var currentId = startThemeId;
        for (var depth = 0; depth < MaxThemeChainDepth && !string.IsNullOrWhiteSpace(currentId) && visited.Add(currentId); depth++)
        {
            var sync = await SyncLockedAsync(lease, [currentId], cancellationToken);
            if (!sync.Succeeded)
            {
                return sync.StoreError ?? $"主题 {currentId} 同步失败";
            }

            if (_directory.Find(currentId)?.Manifest.Parent is not { Length: > 0 } parentId)
            {
                break;
            }

            currentId = parentId;
        }

        return null;
    }

    private async Task<string?> RemoveFromStoreVerifiedAsync(string themeId, CancellationToken cancellationToken)
    {
        try
        {
            var removed = await _packages!.RemoveAsync(themeId, cancellationToken: cancellationToken);
            if (removed)
            {
                return null;
            }

            var stillPresent = (await _packages.ListAsync(cancellationToken)).Any(p => p.Id == themeId);
            return stillPresent ? "共享存储中仍存在该主题包" : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThemingLog.ThemePackageStoreFailed(_logger, themeId, ex.Message);
            return ex.Message;
        }
    }

    private async Task<string?> DeletePointerLockedAsync(string pointer)
    {
        await _localGate.WaitAsync(CancellationToken.None);
        try
        {
            return await RetryPointerAsync(() => File.Delete(pointer));
        }
        finally
        {
            _localGate.Release();
        }
    }

    private async Task<(HashSet<string> Active, HashSet<string> Ancestors, bool Reliable)> ActiveThemesAsync(bool includeStored, CancellationToken cancellationToken)
    {
        ShellDescriptor? stored = null;
        if (includeStored && _descriptors is not null)
        {
            try
            {
                stored = await _descriptors.LoadAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ThemingLog.ThemePackageStoreFailed(_logger, "*", ex.Message);
                return ([], [], false);
            }
        }

        return await InspectActiveThemesAsync(stored, requireCompleteStoredChain: true, cancellationToken);
    }

    /// <summary>综合本机 Shell 已加载链、本机 Descriptor 链与持久化存储活跃链，收集全部活跃主题及其祖先。</summary>
    private Task<(HashSet<string> Active, HashSet<string> Ancestors, bool Reliable)> InspectActiveThemesAsync(
        ShellDescriptor? storedDescriptor,
        bool requireCompleteStoredChain,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var active = new HashSet<string>(StringComparer.Ordinal);
        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        var reliable = true;

        if (_shells.IsReady)
        {
            var runtimeChain = _shells.Current.Registries.Get<ThemeExtensionRegistry>().Chain;
            if (runtimeChain.Count > 0)
            {
                active.Add(runtimeChain[0].Id);
                for (var i = 1; i < runtimeChain.Count; i++)
                {
                    ancestors.Add(runtimeChain[i].Id);
                }
            }

            AddThemeChain(_shells.Current.Descriptor.Theme, requireComplete: false);
            if (_shells.Current.IsSafeMode)
            {
                AddThemeChain(_shells.SafeMode?.Requested.Theme, requireComplete: false);
            }
        }

        if (storedDescriptor?.Theme is { Length: > 0 } storedTheme)
        {
            AddThemeChain(storedTheme, requireComplete: requireCompleteStoredChain);
        }

        return Task.FromResult((active, ancestors, reliable));

        void AddThemeChain(string? headId, bool requireComplete)
        {
            if (string.IsNullOrWhiteSpace(headId))
            {
                return;
            }

            active.Add(headId);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var info = _directory.Find(headId);
            if (info is null)
            {
                if (requireComplete)
                {
                    reliable = false;
                }

                return;
            }

            visited.Add(info.Id);
            var currentInfo = info;
            while (currentInfo.Manifest.Parent is { Length: > 0 } parentId && visited.Add(parentId))
            {
                ancestors.Add(parentId);
                currentInfo = _directory.Find(parentId);
                if (currentInfo is null)
                {
                    if (requireComplete)
                    {
                        reliable = false;
                    }

                    break;
                }
            }
        }
    }

    private async Task<(ShellDescriptor? Descriptor, string? Error)> TryLoadStoredDescriptorAsync(CancellationToken cancellationToken)
    {
        if (_descriptors is null)
        {
            return (null, null);
        }

        try
        {
            return (await _descriptors.LoadAsync(cancellationToken), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThemingLog.ThemePackageStoreFailed(_logger, "*", ex.Message);
            return (null, ex.Message);
        }
    }

    /// <summary>只把库里描述的版本 + 1（本进程不重建）：别的进程轮询到就同步主题包、按新文件重建。</summary>
    private async Task<ShellChangeResult> BumpStoredAsync(ShellDescriptor stored)
    {
        var next = stored with { Version = stored.Version + 1 };
        try
        {
            await _descriptors!.SaveAsync(next, CancellationToken.None);
            return new ShellChangeResult(ShellChangeKind.Applied, next.Version) { Descriptor = next };
        }
        catch (ShellDescriptorConflictException ex)
        {
            // 别的节点刚改过描述：它们本来就要重建，用的也是新文件
            return new ShellChangeResult(ShellChangeKind.Conflict, stored.Version, ex.Message);
        }
    }

    /// <summary>链上有这个主题的其他主题（子主题、孙主题）：它们的预览 Shell 也在用它的文件。</summary>
    private List<string> ChildrenOf(string themeId) =>
        [.. _directory.List().Where(t => t.Id != themeId && _directory.ChainIds(t.Id).Contains(themeId, StringComparer.Ordinal)).Select(static t => t.Id)];

    private ThemeShellLease? TryLease()
    {
        if (!_shells.IsReady)
        {
            return null;
        }

        try
        {
            return _shells.Current.Services.GetService<ThemeShellLease>();
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>原子换 <c>{id}/current</c>：写临时文件再覆盖移动（被占用时重试，见 <see cref="RetryPointerAsync"/>）。换上了返回 <see langword="null"/>，否则返回原因（临时文件已删）。</summary>
    private async Task<string?> TryWritePointerAsync(string themeDirectory, string versionName)
    {
        await _localGate.WaitAsync(CancellationToken.None);
        var temp = Path.Combine(themeDirectory, $".{ThemeDirectory.CurrentFileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            var pointer = Path.Combine(themeDirectory, ThemeDirectory.CurrentFileName);
            Directory.CreateDirectory(themeDirectory);
            await File.WriteAllTextAsync(temp, versionName, CancellationToken.None);
            return await RetryPointerAsync(() => File.Move(temp, pointer, overwrite: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;   // 临时文件都写不进去
        }
        finally
        {
            TryDeleteFile(temp);   // 换上了它已经不在了
            _localGate.Release();
        }
    }

    /// <summary>
    /// 改指针文件（覆盖移动、删除）：别的请求正读着它时（主题目录每次查找都读指针）Windows 上可能共享冲突，隔一会儿再试，最多 <see cref="PointerAttempts"/> 次。
    /// 做成了返回 <see langword="null"/>，否则返回最后一次的原因。
    /// </summary>
    private static async Task<string?> RetryPointerAsync(Action change)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                change();
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= PointerAttempts)
                {
                    return ex.Message;
                }
            }

            await Task.Delay(PointerRetryDelay, CancellationToken.None);
        }
    }

    /// <summary>换上失败后把指针换回旧版本并删掉新目录；原来没装（随部署的那份在用）就整个 ID 目录去掉。指针换不回时返回原因（新目录留着：指针还指着它）。</summary>
    private async Task<string?> RestorePointerAsync(string themeDirectory, string? previousName, string target)
    {
        if (previousName is not null)
        {
            if (await TryWritePointerAsync(themeDirectory, previousName) is { } error)
            {
                return error;
            }

            _pipeline.TryDeleteDirectory(target);
            return null;
        }

        var pointer = Path.Combine(themeDirectory, ThemeDirectory.CurrentFileName);
        if (await DeletePointerLockedAsync(pointer) is { } stuck)
        {
            return stuck;
        }

        _pipeline.TryDeleteDirectory(themeDirectory);
        return null;
    }

    private enum RemovalCheckResult
    {
        NotConfirmed,
        ConfirmedRemoved,
        QueryFailed,
    }

    private async Task<RemovalCheckResult> CheckRemovalStatusAsync(InstalledPackageInfo info, CancellationToken cancellationToken)
    {
        if (_packages is not IThemePackageSyncHistory history)
        {
            return RemovalCheckResult.NotConfirmed;
        }

        try
        {
            var path = Path.Combine(_directory.InstallRoot!, info.Id, StoredMarkerFileName);
            if (!File.Exists(path))
            {
                return RemovalCheckResult.NotConfirmed;
            }

            var marker = await File.ReadAllTextAsync(path, cancellationToken);
            var parts = marker.Split(' ');
            if (parts.Length != 2
                || !Guid.TryParseExact(parts[0], "N", out var generation)
                || !string.Equals(info.Sha256, parts[1], StringComparison.OrdinalIgnoreCase))
            {
                return RemovalCheckResult.NotConfirmed;
            }

            return await history.WasRemovedAsync(info.Id, generation, cancellationToken)
                ? RemovalCheckResult.ConfirmedRemoved
                : RemovalCheckResult.NotConfirmed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThemingLog.ThemePackageStoreFailed(_logger, info.Id, ex.Message);
            return RemovalCheckResult.QueryFailed;
        }
    }

    private string? ReadStoredGeneration(string themeId)
    {
        if (_directory.InstallRoot is not { } root)
        {
            return null;
        }

        var path = Path.Combine(root, themeId, StoredMarkerFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var parts = File.ReadAllText(path).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 2 ? parts[0] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private ReplaceTargetIdentity CaptureTargetIdentity(string themeId, ThemeInfo? existing)
    {
        if (existing is null)
        {
            return new ReplaceTargetIdentity("none", null, null, null);
        }

        if (existing.Origin == ThemeOrigin.Bundled)
        {
            return new ReplaceTargetIdentity("bundled", existing.Manifest.Version, null, null);
        }

        var sha256 = _pipeline.ReadMetadata(existing.Directory)?.Sha256;
        var generation = ReadStoredGeneration(themeId);
        return new ReplaceTargetIdentity("installed", existing.Manifest.Version, sha256, generation);
    }

    /// <summary>仅给共享库确认的这份包写安装标识。旧格式标记会在下次正向同步时升级。</summary>
    private async Task MarkStoredAsync(string themeDirectory, InstalledPackageInfo info, bool observed, CancellationToken cancellationToken)
    {
        var path = Path.Combine(themeDirectory, StoredMarkerFileName);
        try
        {
            if (observed && _packages is IThemePackageSyncHistory history
                && await history.ObserveAsync(info.Id, info.Sha256, cancellationToken) is { } generation)
            {
                var marker = $"{generation:N} {info.Sha256}";
                if (!File.Exists(path) || await File.ReadAllTextAsync(path, cancellationToken) != marker)
                {
                    await File.WriteAllTextAsync(path, marker, cancellationToken);
                }

                return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThemingLog.ThemeStoredMarkerFailed(_logger, info.Id, ex.Message);
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ThemingLog.ThemeStoredMarkerFailed(_logger, info.Id, ex.Message);
        }
    }

    private async Task<(bool Succeeded, List<(StoredPackageInfo Info, byte[] Bytes)> Entries, string? Error)> CaptureStoreBackupAsync(string themeId, CancellationToken cancellationToken)
    {
        var entries = new List<(StoredPackageInfo Info, byte[] Bytes)>();
        try
        {
            var rows = (await _packages!.ListAsync(cancellationToken))
                .Where(r => r.Id == themeId)
                .OrderByDescending(static r => r.InstalledAt)
                .ToList();
            foreach (var row in rows)
            {
                await using var stream = await _packages.OpenAsync(row.Id, row.Version, cancellationToken);
                if (stream is null)
                {
                    continue;
                }

                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, cancellationToken);
                entries.Add((row, buffer.ToArray()));
            }

            return (true, entries, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThemingLog.ThemePackageStoreFailed(_logger, themeId, ex.Message);
            return (false, entries, ex.Message);
        }
    }

    /// <summary>多实例：包存一份到共享存储，再删掉同 ID 的旧版本行（先存后删：别的节点同步时不会看到「这个主题没了」）；失败时向上抛出由调用方回滚。</summary>
    private async Task SaveToStoreStrictAsync(SpooledPackage spooled, InstalledPackageInfo metadata, CancellationToken cancellationToken)
    {
        await using (var content = spooled.OpenRead())
        {
            await _packages!.SaveAsync(
                new StoredPackageInfo(metadata.Id, metadata.Version, metadata.Sha256, metadata.Source, metadata.Signer, metadata.Fingerprint, metadata.InstalledAt, content.Length),
                content,
                cancellationToken);
        }

        foreach (var row in (await _packages.ListAsync(cancellationToken)).Where(r => r.Id == metadata.Id && r.Version != metadata.Version))
        {
            await _packages.RemoveAsync(metadata.Id, row.Version, cancellationToken);
        }
    }

    /// <summary>换上失败后把共享存储恢复为安装前实际快照；无快照时按旧版本目录副本恢复或移除新行。</summary>
    private async Task RestoreStoreFromBackupAsync(
        string themeId,
        string failedVersion,
        IReadOnlyList<(StoredPackageInfo Info, byte[] Bytes)>? storeBackup,
        string? previous,
        CancellationToken cancellationToken)
    {
        if (_packages is null || !_pluginOptions.Value.SyncPackages)
        {
            return;
        }

        try
        {
            if (storeBackup is { Count: > 0 })
            {
                var restoredVersions = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (info, bytes) in storeBackup)
                {
                    await using var buffer = new MemoryStream(bytes, writable: false);
                    await _packages.SaveAsync(info, buffer, cancellationToken);
                    restoredVersions.Add(info.Version);
                }

                if (!restoredVersions.Contains(failedVersion))
                {
                    await _packages.RemoveAsync(themeId, failedVersion, cancellationToken);
                }

                return;
            }

            var prevInfo = previous is null ? null : _pipeline.ReadMetadata(previous);
            var copy = previous is null ? null : Path.Combine(previous, PackagePipeline.PackageCopyFileName);
            if (storeBackup is null && prevInfo is not null && copy is not null && File.Exists(copy))
            {
                await using var content = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
                await _packages.SaveAsync(new StoredPackageInfo(prevInfo.Id, prevInfo.Version, prevInfo.Sha256, prevInfo.Source, prevInfo.Signer, prevInfo.Fingerprint, prevInfo.InstalledAt, content.Length), content, cancellationToken);
            }

            if (storeBackup is { Count: 0 } || prevInfo is null || prevInfo.Version != failedVersion)
            {
                await _packages.RemoveAsync(themeId, failedVersion, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThemingLog.ThemePackageStoreFailed(_logger, themeId, ex.Message);
        }
    }

    /// <summary>
    /// 旧版本目录的善后（后台分离上下文执行）：等 <paramref name="waitFor"/>（本进程旧 Shell 的租约释放），再等宽限期；
    /// 等待结束后进入 <see cref="SiteMutationLock"/> + <see cref="_localGate"/> 复核当前指针与目标安全后再移走旧目录并卸载上下文，避免同版本/回退窗口误删正要切换的目录。
    /// </summary>
    private void ScheduleCleanup(string themeId, string? previous, string keep, Task? waitFor, bool untilReleased)
    {
        var stopping = _stopping.Token;
        var shell = _shellOptions.Value;
        var timeout = shell.StopTimeout + shell.DrainTimeout + TimeSpan.FromMinutes(1);
        var poll = _descriptors is not null && shell.DescriptorPollInterval > TimeSpan.Zero ? shell.DescriptorPollInterval : TimeSpan.Zero;
        var grace = poll + shell.StopTimeout + shell.DrainTimeout;
        _ = SiteMutationLock.RunDetached(async () =>
        {
            try
            {
                if (waitFor is not null)
                {
                    try
                    {
                        await (untilReleased ? waitFor.WaitAsync(stopping) : waitFor.WaitAsync(timeout, _time, stopping));
                    }
                    catch (TimeoutException)
                    {
                        if (previous is not null)
                        {
                            ThemingLog.ThemeCleanupDeferred(_logger, themeId, previous, "旧 Shell 没有按时回收");
                        }

                        return;
                    }
                }

                await Task.Delay(grace, _time, stopping);
                string? retired = null;
                await _mutationLock.ExecuteAsync(
                    "theme-cleanup",
                    async (_, ct) =>
                    {
                        await _localGate.WaitAsync(ct);
                        try
                        {
                            var currentDirectory = _directory.CurrentDirectory(themeId);
                            _loader.Release(themeId, currentDirectory ?? keep);
                            if (previous is not null && !string.Equals(previous, currentDirectory, StringComparison.OrdinalIgnoreCase) && Directory.Exists(previous))
                            {
                                var moved = Path.Combine(Path.GetDirectoryName(previous)!, $".{Path.GetFileName(previous)}.old-{Guid.NewGuid():N}");
                                try
                                {
                                    Directory.Move(previous, moved);
                                    retired = moved;
                                }
                                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                                {
                                    ThemingLog.ThemeCleanupDeferred(_logger, themeId, previous, ex.Message);
                                }
                            }
                        }
                        finally
                        {
                            _localGate.Release();
                        }
                    },
                    stopping);

                if (retired is not null && !_pipeline.TryDeleteDirectory(retired))
                {
                    ThemingLog.ThemeCleanupDeferred(_logger, themeId, retired, "被占用");
                }
            }
            catch (OperationCanceledException)
            {
                // 宿主停机：留到下次启动时清
            }
            catch (ObjectDisposedException)
            {
                // 同上
            }
            catch (TimeoutException)
            {
                if (previous is not null)
                {
                    ThemingLog.ThemeCleanupDeferred(_logger, themeId, previous, "等待站点写锁超时");
                }
            }
        });
    }

    /// <summary>启动时（第一次同步、Shell 就绪之前）清安装根：没有指针的 ID 目录、不是指针指向的版本目录与文件（<see cref="StoredMarkerFileName"/> 留着）、过期的暂存。</summary>
    private async Task CleanupAtStartupAsync(CancellationToken cancellationToken)
    {
        if (_shells.IsReady || _directory.InstallRoot is not { } root || !Directory.Exists(root) || Interlocked.Exchange(ref _cleaned, 1) != 0)
        {
            return;
        }

        await PurgePendingAsync(cancellationToken);
        await _localGate.WaitAsync(cancellationToken);
        try
        {
            foreach (var themeDirectory in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(themeDirectory);
                if (!ThemeManifest.IsValidId(name))
                {
                    continue;
                }

                if (ThemeDirectory.ReadPointer(themeDirectory) is not { } pointer)
                {
                    _pipeline.TryDeleteDirectory(themeDirectory);
                    continue;
                }

                foreach (var entry in Directory.EnumerateFileSystemEntries(themeDirectory))
                {
                    var entryName = Path.GetFileName(entry);
                    if (entryName == ThemeDirectory.CurrentFileName || entryName == pointer || entryName == StoredMarkerFileName)
                    {
                        continue;
                    }

                    if (Directory.Exists(entry))
                    {
                        _pipeline.TryDeleteDirectory(entry);
                    }
                    else
                    {
                        TryDeleteFile(entry);
                    }
                }
            }
        }
        finally
        {
            _localGate.Release();
        }
    }

    private string? PendingRoot => _directory.InstallRoot is { } root ? Path.Combine(root, PendingDirectoryName) : null;

    private async Task PurgePendingAsync(CancellationToken cancellationToken)
    {
        await _pendingGate.WaitAsync(cancellationToken);
        try
        {
            PurgePendingLocked();
        }
        finally
        {
            _pendingGate.Release();
        }
    }

    /// <summary>暂存上传的包：<c>.pending/{id}.nupkg</c> 与 <c>.pending/{id}.json</c>（含替换前主题身份凭据）。</summary>
    private async Task<string?> KeepPendingAsync(SpooledPackage spooled, ThemeInstallOptions install, InstallRequest request, ThemeInfo? existing, CancellationToken cancellationToken)
    {
        if (PendingRoot is not { } pendingRoot)
        {
            return null;
        }

        var identity = existing is null ? new ReplaceTargetIdentity("none", null, null, null) : CaptureTargetIdentity(existing.Id, existing);
        var pendingId = Guid.NewGuid().ToString("N");
        await _pendingGate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(pendingRoot);
            File.Copy(spooled.FilePath, Path.Combine(pendingRoot, pendingId + ".nupkg"), overwrite: true);
            var info = new PendingPackageInfo
            {
                CreatedAt = _time.GetUtcNow(),
                Source = spooled.Source,
                Sha256 = spooled.Sha256!,
                Force = install.Force,
                Audit = install.Audit,
                AllowAssembly = install.AllowAssembly,
                RequiredId = request.RequiredId,
                PackageId = request.PackageId,
                ReplacedOrigin = identity.Origin,
                ReplacedVersion = identity.Version,
                ReplacedSha256 = identity.Sha256,
                ReplacedGeneration = identity.Generation,
            };
            File.WriteAllText(Path.Combine(pendingRoot, pendingId + ".json"), JsonSerializer.Serialize(info, PendingJsonContext.Default.PendingPackageInfo));
            return pendingId;
        }
        finally
        {
            _pendingGate.Release();
        }
    }

    private async Task<(PendingPackageInfo Info, string ClaimedPackagePath, string ClaimedJsonPath)?> ClaimPendingAsync(string pendingId, CancellationToken cancellationToken)
    {
        if (PendingRoot is not { } pendingRoot || !IsPendingId(pendingId))
        {
            return null;
        }

        await _pendingGate.WaitAsync(cancellationToken);
        try
        {
            PurgePendingLocked();
            var json = Path.Combine(pendingRoot, pendingId + ".json");
            var package = Path.Combine(pendingRoot, pendingId + ".nupkg");
            if (!File.Exists(json) || !File.Exists(package))
            {
                return null;
            }

            var claimId = Guid.NewGuid().ToString("N");
            var claimedJson = Path.Combine(pendingRoot, $".{pendingId}.{claimId}.json");
            var claimedPackage = Path.Combine(pendingRoot, $".{pendingId}.{claimId}.nupkg");
            try
            {
                File.Move(json, claimedJson);
                File.Move(package, claimedPackage);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDeleteFile(claimedJson);
                TryDeleteFile(claimedPackage);
                return null;
            }

            try
            {
                var info = JsonSerializer.Deserialize(File.ReadAllText(claimedJson), PendingJsonContext.Default.PendingPackageInfo);
                if (info is null)
                {
                    TryDeleteFile(claimedJson);
                    TryDeleteFile(claimedPackage);
                    return null;
                }

                return (info, claimedPackage, claimedJson);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                TryDeleteFile(claimedJson);
                TryDeleteFile(claimedPackage);
                return null;
            }
        }
        finally
        {
            _pendingGate.Release();
        }
    }

    private PendingPackageInfo? ReadPendingInfoLocked(string pendingId)
    {
        if (PendingRoot is not { } pendingRoot || !IsPendingId(pendingId))
        {
            return null;
        }

        var json = Path.Combine(pendingRoot, pendingId + ".json");
        var package = Path.Combine(pendingRoot, pendingId + ".nupkg");
        if (!File.Exists(json) || !File.Exists(package))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(json), PendingJsonContext.Default.PendingPackageInfo);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool DeletePendingLocked(string pendingId)
    {
        if (PendingRoot is not { } pendingRoot || !IsPendingId(pendingId))
        {
            return false;
        }

        var json = Path.Combine(pendingRoot, pendingId + ".json");
        var package = Path.Combine(pendingRoot, pendingId + ".nupkg");
        var existed = File.Exists(json) || File.Exists(package);
        TryDeleteFile(json);
        TryDeleteFile(package);
        return existed;
    }

    /// <summary>删掉过期的暂存（需在 <see cref="_pendingGate"/> 内调用）。</summary>
    private void PurgePendingLocked()
    {
        if (PendingRoot is not { } pendingRoot || !Directory.Exists(pendingRoot))
        {
            return;
        }

        var now = _time.GetUtcNow();
        foreach (var json in Directory.EnumerateFiles(pendingRoot, "*.json"))
        {
            var fileName = Path.GetFileName(json);
            if (fileName.StartsWith('.'))
            {
                continue;
            }

            var pendingId = Path.GetFileNameWithoutExtension(json);
            var info = ReadPendingInfoLocked(pendingId);
            if (info is null || now - info.CreatedAt > PendingLifetime)
            {
                DeletePendingLocked(pendingId);
            }
        }

        // 只剩包没有说明的（写到一半）或异常残留的 claimed 临时文件：按文件时间算
        foreach (var package in Directory.EnumerateFiles(pendingRoot, "*.nupkg"))
        {
            if (Path.GetFileName(package).StartsWith('.'))
            {
                if (now - new DateTimeOffset(File.GetLastWriteTimeUtc(package), TimeSpan.Zero) > PendingLifetime)
                {
                    TryDeleteFile(package);
                }

                continue;
            }

            if (!File.Exists(Path.ChangeExtension(package, ".json")) && now - new DateTimeOffset(File.GetLastWriteTimeUtc(package), TimeSpan.Zero) > PendingLifetime)
            {
                TryDeleteFile(package);
            }
        }
    }

    private static bool IsPendingId(string pendingId) => pendingId.Length == 32 && pendingId.All(char.IsAsciiHexDigitLower);

    private static void TryDeleteFile(string path) => Kernel.IO.FileCleanup.TryDeleteFile(path);

    /// <summary>一次安装的来历：从源装时要求的主题 ID 与包 ID、是否来自共享存储（同步）、沿用的安装时间、待替换目标身份凭据。</summary>
    private sealed record InstallRequest(
        string? RequiredId = null,
        string? PackageId = null,
        bool FromStore = false,
        DateTimeOffset? InstalledAt = null,
        SemanticVersion? UpgradeTarget = null,
        ReplaceTargetIdentity? ReplaceIdentity = null);

    private sealed record PreparedThemePackage(
        string File,
        string Sha256,
        ThemeManifest Manifest,
        SemanticVersion Version,
        string Strip,
        string? LibPrefix,
        List<string> AssemblyEntries,
        string? MainAssembly,
        PluginSignatureInfo? Signature,
        PackageNuspec? Nuspec,
        List<PluginAuditFinding> PreFindings);

    private readonly record struct ReplaceTargetIdentity(string? Origin, string? Version, string? Sha256, string? Generation);
}

/// <summary>暂存的包的说明（<c>.pending/{id}.json</c>）。</summary>
internal sealed class PendingPackageInfo
{
    /// <summary>暂存时间。</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>来源（上传或源名）。</summary>
    public string Source { get; set; } = PackagePipeline.UploadSource;

    /// <summary>包的 SHA-256。</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>当时的「强制」。</summary>
    public bool Force { get; set; }

    /// <summary>当时的「审计」。</summary>
    public bool Audit { get; set; } = true;

    /// <summary>当时是否允许带程序集。</summary>
    public bool AllowAssembly { get; set; }

    /// <summary>从源装时要求的主题 ID。</summary>
    public string? RequiredId { get; set; }

    /// <summary>从源装时的包 ID。</summary>
    public string? PackageId { get; set; }

    /// <summary>待替换主题在待确认时的来源（<c>none</c> / <c>bundled</c> / <c>installed</c>）。</summary>
    public string? ReplacedOrigin { get; set; }

    /// <summary>待替换主题在待确认时的版本号。</summary>
    public string? ReplacedVersion { get; set; }

    /// <summary>待替换主题在待确认时的本地包 SHA-256。</summary>
    public string? ReplacedSha256 { get; set; }

    /// <summary>待替换主题在待确认时的共享存储安装代次。</summary>
    public string? ReplacedGeneration { get; set; }
}

/// <summary>暂存说明的序列化上下文。</summary>
[JsonSerializable(typeof(PendingPackageInfo))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class PendingJsonContext : JsonSerializerContext;
