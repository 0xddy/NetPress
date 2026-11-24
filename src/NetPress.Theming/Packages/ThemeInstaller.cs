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
/// <see cref="IThemeInstaller"/> 的实现（宿主单例，全部写操作用一把锁串行）：落盘、取包、签名、程序集审计与解包走内核的 <see cref="PackagePipeline"/>（配置读 <c>Plugins:*</c>），
/// 主题专有的是清单（<c>theme.json</c> 在包根或唯一顶级目录下）、保留 ID、父主题与必需插件的提示、同 ID 已装时的暂存（<c>{InstallRoot}/.pending/</c>，两小时过期），
/// 以及按版本分目录 + <c>current</c> 指针的换上方式：新版本解到 <c>{id}/{version}_{sha8}/</c>，原子改指针；当前主题链上的主题再重建 Shell（描述版本 + 1，其他节点跟着同步、重建），
/// 构建失败把指针改回去。旧版本目录等用它的旧 Shell 回收（<see cref="ThemeShellLease"/>）后再卸载程序集上下文、删掉；删不掉的留到启动时清。
/// </summary>
/// <param name="directory">主题目录。</param>
/// <param name="loader">主题程序集加载器。</param>
/// <param name="pipeline">包管线。</param>
/// <param name="shells">Shell 管理器。</param>
/// <param name="plugins">插件目录（必需插件的提示、更新当前主题时一并启用）。</param>
/// <param name="pluginOptions">插件选项（不可变部署、签名、源、同步共用）。</param>
/// <param name="shellOptions">Shell 选项（旧 Shell 回收的超时）。</param>
/// <param name="time">时钟。</param>
/// <param name="logger">日志。</param>
/// <param name="erasers">删主题数据的实现。</param>
/// <param name="descriptors">站点描述存储；没有时只重建不保存（测试、没有数据层）。</param>
/// <param name="packages">共享包存储（多实例）；没有就是单实例。</param>
public sealed class ThemeInstaller(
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
    IPluginPackageStore? packages = null) : IThemeInstaller, IDisposable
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

    // 换 current 指针时的重试：别的线程正读着指针文件时覆盖移动可能失败（Windows 的共享冲突），一般几毫秒就让开
    private const int PointerAttempts = 10;
    private static readonly TimeSpan PointerRetryDelay = TimeSpan.FromMilliseconds(50);

    // 后台与 REST 用作路径段的字面量（/admin/themes/current/…、DELETE /admin/themes/preview……）：主题 ID 不能是它们
    private static readonly HashSet<string> ReservedIds = new(StringComparer.Ordinal) { "current", "preview", "add", "install", "installed", "search", "updates" };

    // Force 也越不过的错误：签名、哈希、保留 ID、已存在、带程序集但无权
    private static readonly HashSet<string> NotForceable = new(StringComparer.Ordinal) { "signature", "hash", "reserved-id", "exists", "assembly-not-allowed" };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<string, PluginUpdateInfo> _available = new(StringComparer.Ordinal);
    private int _cleaned;
    private int _disposed;

    /// <inheritdoc />
    public string? InstallRoot => directory.InstallRoot;

    /// <inheritdoc />
    public bool CanInstall => directory.InstallRoot is not null && pluginOptions.Value.AllowRuntimeInstall;

    /// <inheritdoc />
    public IReadOnlyList<PluginUpdateInfo> Available => [.. _available.Values.OrderBy(static u => u.Id, StringComparer.Ordinal)];

    /// <inheritdoc />
    public async Task<ThemeInstallResult> InstallAsync(Stream package, ThemeInstallOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var install = options ?? new ThemeInstallOptions();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (Precheck() is { } refused)
            {
                return refused;
            }

            PurgePending();
            using var spooled = await pipeline.SpoolAsync(package, install.ExpectedSha256, PackagePipeline.UploadSource, cancellationToken);
            return await InstallSpooledAsync(spooled, install, new InstallRequest(), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<ThemeInstallResult> InstallAsync(string packageId, string? version = null, ThemeInstallOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        var install = options ?? new ThemeInstallOptions();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (Precheck() is { } refused)
            {
                return refused;
            }

            PurgePending();
            using var spooled = await pipeline.FetchAsync(packageId, version, install.Source, install.ExpectedSha256, cancellationToken);
            return await InstallSpooledAsync(spooled, install, new InstallRequest(RequiredId: packageId, PackageId: packageId), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<ThemeInstallResult> InstallFromUrlAsync(Uri url, ThemeInstallOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        var install = options ?? new ThemeInstallOptions();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (Precheck() is { } refused)
            {
                return refused;
            }

            PurgePending();
            using var spooled = await pipeline.DownloadAsync(url, install.ExpectedSha256, cancellationToken);
            return await InstallSpooledAsync(spooled, install, new InstallRequest(), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public Task<ThemeInstallResult> ReplaceAsync(string pendingId, CancellationToken cancellationToken = default) =>
        ReplaceAsync(pendingId, allowAssembly: false, cancellationToken);

    /// <inheritdoc />
    public async Task<ThemeInstallResult> ReplaceAsync(string pendingId, bool allowAssembly, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pendingId);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (Precheck() is { } refused)
            {
                return refused;
            }

            PurgePending();
            if (ReadPending(pendingId) is not { } pending)
            {
                return Failed("pending-expired", "原上传文件已过期。请返回并重新上传该文件。");
            }

            SpooledPackage spooled;
            await using (var content = new FileStream(pending.PackagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous))
            {
                spooled = await pipeline.SpoolAsync(content, pending.Info.Sha256, pending.Info.Source, cancellationToken);
            }

            DeletePending(pendingId);
            using (spooled)
            {
                var install = new ThemeInstallOptions { Replace = true, Force = pending.Info.Force, Audit = pending.Info.Audit, AllowAssembly = allowAssembly };
                return await InstallSpooledAsync(spooled, install, new InstallRequest(RequiredId: pending.Info.RequiredId, PackageId: pending.Info.PackageId), cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> DiscardAsync(string pendingId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pendingId);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            PurgePending();
            return DeletePending(pendingId);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take = 20, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return pipeline.SearchAsync(query, take, PackagePipeline.ThemePackageType, PackagePipeline.ThemeTag, cancellationToken);
    }

    /// <inheritdoc />
    public IReadOnlyList<InstalledPackageInfo> Installed()
    {
        if (directory.InstallRoot is not { } root || !Directory.Exists(root))
        {
            return [];
        }

        var installed = new List<InstalledPackageInfo>();
        foreach (var themeDirectory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            if (directory.CurrentDirectory(Path.GetFileName(themeDirectory)) is { } current && pipeline.ReadMetadata(current) is { } info)
            {
                installed.Add(info);
            }
        }

        return installed;
    }

    /// <inheritdoc />
    public async Task<PluginUninstallResult> DeleteAsync(string themeId, bool deleteData = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!pluginOptions.Value.AllowRuntimeInstall)
            {
                return new PluginUninstallResult(false, "不可变部署模式（Plugins:AllowRuntimeInstall=false）：不能删除主题", "immutable");
            }

            if (directory.InstallRoot is null)
            {
                return new PluginUninstallResult(false, "没有配置主题安装目录（Themes:InstallDirectory）", "install-directory");
            }

            return await DeleteCoreAsync(themeId, deleteData, fromSync: false, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PluginUpdateInfo>> CheckAsync(CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var info in Installed())
        {
            if (info.PackageId is not { Length: > 0 } packageId || HasNoSource(info) || !SemanticVersion.TryParse(info.Version, out var current))
            {
                continue;
            }

            // 同插件更新：只要比当前高的；当前是正式版就不考虑预发布
            var best = (await pipeline.VersionsAsync(packageId, cancellationToken))
                .Select(static v => (Info: v, Version: SemanticVersion.TryParse(v.Version, out var parsed) ? parsed : null))
                .Where(c => c.Version is not null && c.Version > current && (current.IsPrerelease || !c.Version.IsPrerelease))
                .OrderByDescending(static c => c.Version)
                .FirstOrDefault();
            if (best.Version is not null)
            {
                _available[info.Id] = new PluginUpdateInfo(info.Id, current, best.Version, best.Info.Source, now);
                found.Add(info.Id);
                ThemingLog.ThemeUpdateAvailable(logger, info.Id, current, best.Version, best.Info.Source);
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
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (Precheck() is { } refused)
            {
                return refused;
            }

            var info = Installed().FirstOrDefault(i => i.Id == themeId);
            if (info is null)
            {
                return directory.FindBundled(themeId) is not null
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

            using var spooled = await pipeline.FetchAsync(packageId, target?.ToNormalizedString() ?? version, target is null ? null : options?.Source, cancellationToken: cancellationToken);
            var result = await InstallSpooledAsync(spooled, install, new InstallRequest(RequiredId: themeId, PackageId: packageId, UpgradeTarget: target), cancellationToken);
            if (result.Succeeded)
            {
                _available.TryRemove(themeId, out _);
            }

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 多实例同步：只认主题 ID 形状的行（插件 ID 带点，主题 ID 不带）；同 ID 取安装时间最新的一行，本地 <c>current</c> 的哈希不同就装上它（替换、不审计、比对哈希、沿用存储里的安装时间）。
    /// 从当前共享库确认同一次安装的明确卸载记录，且当前主题和父链均未使用时，才移除本地副本。
    /// 不重建 Shell：描述轮询随后按新描述重建。
    /// 第一次在 Shell 就绪之前调用时（启动）先清安装根里的残留：没有指针的 ID 目录、不是指针指向的版本目录、过期的暂存。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>装上（或换成存储里那份）的包（<c>id@version</c>）。</returns>
    public async Task<IReadOnlyList<string>> SyncAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            CleanupAtStartup();
            var settings = pluginOptions.Value;
            if (packages is null || !settings.SyncPackages || !settings.AllowRuntimeInstall || directory.InstallRoot is null)
            {
                return [];
            }

            IReadOnlyList<StoredPackageInfo> stored;
            try
            {
                stored = await packages.ListAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ThemingLog.ThemePackageStoreFailed(logger, "*", ex.Message);   // 没装站点、表还没建
                return [];
            }

            var rows = stored.Where(static r => ThemeManifest.IsValidId(r.Id)).GroupBy(static r => r.Id, StringComparer.Ordinal).Select(static g => g.MaxBy(static r => r.InstalledAt)!).ToList();
            var synced = new List<string>();
            foreach (var row in rows)
            {
                if (directory.CurrentDirectory(row.Id) is { } current && pipeline.ReadMetadata(current) is { } local && string.Equals(local.Sha256, row.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    // 存储里就是本地这份：补上「进过共享存储」的标记（标记之前装的、或当时没写成的）
                    await MarkStoredAsync(Path.Combine(directory.InstallRoot!, row.Id), local, observed: true, cancellationToken);
                    continue;
                }

                try
                {
                    await using var content = await packages.OpenAsync(row.Id, row.Version, cancellationToken);
                    if (content is null)
                    {
                        continue;
                    }

                    using var spooled = await pipeline.SpoolAsync(content, row.Sha256, row.Source, cancellationToken);
                    // 别的节点已经装过、审过的包：照原样落到本机，带不带程序集当时已经核过
                    var install = new ThemeInstallOptions { Replace = true, Audit = false, Force = true, ExpectedSha256 = row.Sha256, AllowAssembly = true };
                    var result = await InstallSpooledAsync(spooled, install, new InstallRequest(FromStore: true, InstalledAt: row.InstalledAt), cancellationToken);
                    if (result.Succeeded)
                    {
                        synced.Add($"{row.Id}@{row.Version}");
                    }
                    else
                    {
                        ThemingLog.ThemePackageSyncFailed(logger, row.Id, row.Version, result.Errors.LastOrDefault()?.Message ?? "未知原因");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ThemingLog.ThemePackageSyncFailed(logger, row.Id, row.Version, ex.Message);
                }
            }

            // 缺行也可能来自换库或备份恢复。保留旧标记、未确认的包以及其他库的安装。
            var keep = rows.Select(static r => r.Id).ToHashSet(StringComparer.Ordinal);
            var (active, ancestors) = await ActiveThemesAsync(cancellationToken);
            var deleted = 0;
            foreach (var info in Installed())
            {
                if (keep.Contains(info.Id) || active.Contains(info.Id) || ancestors.Contains(info.Id) || !await ConfirmsRemovalAsync(info, cancellationToken))
                {
                    continue;
                }

                if ((await DeleteCoreAsync(info.Id, deleteData: false, fromSync: true, cancellationToken)).Succeeded)
                {
                    deleted++;
                }
            }

            if (synced.Count > 0 || deleted > 0)
            {
                ThemingLog.ThemePackagesSynced(logger, synced.Count, deleted);
            }

            return synced;
        }
        finally
        {
            _gate.Release();
        }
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
        _gate.Dispose();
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
        if (!pluginOptions.Value.AllowRuntimeInstall)
        {
            return Failed("runtime-install-disabled", "不可变部署模式（Plugins:AllowRuntimeInstall=false）：不能安装、替换或更新主题，只能换镜像或程序目录");
        }

        return directory.InstallRoot is null ? Failed("install-directory", "没有配置主题安装目录（Themes:InstallDirectory）") : null;
    }

    private async Task<ThemeInstallResult> InstallSpooledAsync(SpooledPackage spooled, ThemeInstallOptions install, InstallRequest request, CancellationToken cancellationToken)
    {
        if (spooled.Error is { } error)
        {
            return Failed(error.Code, error.Message, sha256: spooled.Sha256);
        }

        var root = directory.InstallRoot!;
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
        var uploaded = Header(manifest);
        var existing = directory.Find(id);
        var current = existing is null ? null : Header(existing.Manifest);
        if (request.UpgradeTarget is { } expected && (version != expected || existing is null || existing.Origin != ThemeOrigin.Installed || existing.Version >= version))
        {
            return Failed("update-changed", "可用更新已变化，请重新检查更新。", id, version, sha256);
        }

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
                return Failed("layout", $"包里没有清单写的程序集 {assembly}（主题目录里的相对路径；nupkg 放在 lib/{{tfm}}/ 下、assembly 只写文件名）", id, version, sha256) with { Uploaded = uploaded, Current = current };
            }

            assemblyEntries.AddRange(entries.Where(e => e.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && MapEntry(e, strip, libPrefix) is not null));
        }

        // 3. 签名（没有 nuspec 的 zip 按没签名处理：要求签名时被拒）
        var findings = new List<PluginAuditFinding>();
        var signature = await pipeline.VerifySignatureAsync(file, findings, cancellationToken);
        if (findings.Any(static f => f.Severity == PluginAuditSeverity.Error && f.Code == "signature"))
        {
            return new ThemeInstallResult(false, ThemeInstallOutcome.Failed, id, version, null, sha256, signature, findings) { Uploaded = uploaded, Current = current };
        }

        // 4. 审计
        var nuspec = await PackagePipeline.ReadNuspecAsync(file, cancellationToken);
        var sharedCopies = new HashSet<string>(StringComparer.Ordinal);
        var hostUnmet = await AuditAsync(file, manifest, version, existing, nuspec, request, install, assemblyEntries, mainAssembly, findings, sharedCopies, cancellationToken);

        // 5. 同 ID 已装（或随部署）且没要求替换：暂存，等确认（替换不会被挡住时才暂存）
        var blocking = findings.Where(f => f.Severity == PluginAuditSeverity.Error && (!install.Force || NotForceable.Contains(f.Code))).ToList();
        if (existing is not null && !install.Replace)
        {
            var canReplace = !hostUnmet && blocking.Count == 0;
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "exists", "该主题已安装。"));
            var pendingId = canReplace ? KeepPending(spooled, install, request) : null;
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
            InstalledAt = request.InstalledAt ?? time.GetUtcNow(),
            Source = spooled.Source,
            Signer = signature?.Subject,
            Fingerprint = signature?.Fingerprint,
            PackageId = nuspec?.Id ?? request.PackageId,
        };

        if (previousName == versionName && pipeline.ReadMetadata(target) is { } same && string.Equals(same.Sha256, sha256, StringComparison.OrdinalIgnoreCase))
        {
            // 同一个包已经是生效的那份：文件不动，只补一份共享存储
            await MarkStoredAsync(themeDirectory, same, request.FromStore || await SaveToStoreAsync(spooled, same, cancellationToken), cancellationToken);

            return new ThemeInstallResult(true, ThemeInstallOutcome.Reinstalled, id, version, target, sha256, signature, findings) { Uploaded = uploaded, Current = current };
        }

        // 用这个主题的：本进程当前主题链（要重建 Shell）、库里描述的主题链（命令行、Shell 还没起来的进程：别的进程在用）、
        // 以它为父主题的子主题的预览（要丢掉）；换指针之前算，换了以后链就变了
        var serving = shells.IsReady ? directory.ChainIds(shells.Current.Descriptor.Theme) : [];
        var inChain = serving.Contains(id, StringComparer.Ordinal);
        var stored = inChain || request.FromStore ? null : await LoadStoredAsync(cancellationToken);
        var inStoredChain = stored is not null && directory.ChainIds(stored.Theme).Contains(id, StringComparer.Ordinal);
        var children = ChildrenOf(id);

        var extracted = await pipeline.ExtractAsync(file, target, new PackageExtractOptions { StripPrefix = strip.Length > 0 ? strip : null, LibPrefix = libPrefix, Excluded = sharedCopies, Metadata = metadata }, cancellationToken);
        if (!extracted.Succeeded)
        {
            return new ThemeInstallResult(false, ThemeInstallOutcome.Failed, id, version, null, sha256, signature, [.. findings, extracted.Error!]) { Uploaded = uploaded, Current = current };
        }

        // 7. 原子换指针（别的请求正读着指针时换不上就重试；始终换不上就不装：删掉新目录，旧版本照常）；
        // 多实例先存共享存储再改描述（别的节点见到描述变了就同步，得能拿到新包）
        if (await TryWritePointerAsync(themeDirectory, versionName) is { } locked)
        {
            pipeline.TryDeleteDirectory(target);
            var message = $"无法换上主题 {id} 的新版本：{themeDirectory} 里的 {ThemeDirectory.CurrentFileName} 指针正被占用（{locked}），请稍后重试。";
            return new ThemeInstallResult(false, ThemeInstallOutcome.Failed, id, version, null, sha256, signature, [.. findings, new PluginAuditFinding(PluginAuditSeverity.Error, "locked", message)]) { Uploaded = uploaded, Current = current };
        }

        await MarkStoredAsync(themeDirectory, metadata, request.FromStore || await SaveToStoreAsync(spooled, metadata, cancellationToken), cancellationToken);

        ShellChangeResult? change = null;
        if (inChain && !request.FromStore && shells.IsReady)
        {
            var rebuilt = await RebuildAsync(id, target, findings, cancellationToken);
            change = rebuilt.Change;
            if (rebuilt.Failure is { } failure)
            {
                // 构建失败（或新版本的父主题缺失）：指针改回去、删掉新目录，共享存储也换回旧包。
                // 指针换不回（一直被占用）时存储照样换回：别的节点不会装上坏版本，本节点重启时的同步按存储里的旧包把指针纠正过来
                try
                {
                    if (await RestorePointerAsync(themeDirectory, previousName, target) is { } stuck)
                    {
                        ThemingLog.ThemePointerRestoreFailed(logger, id, previousName ?? "（随部署的版本）", stuck);
                    }
                    else
                    {
                        loader.Release(id, previous ?? directory.Find(id)?.Directory);
                    }
                }
                finally
                {
                    await RestoreStoreAsync(id, metadata.Version, previous, CancellationToken.None);
                }

                ThemingLog.ThemeInstallRolledBack(logger, id, metadata.Version, failure.Message);
                return new ThemeInstallResult(false, ThemeInstallOutcome.Failed, id, version, null, sha256, signature, [.. findings, failure]) { Uploaded = uploaded, Current = current, Shell = change };
            }

            ScheduleCleanup(id, previous, target, rebuilt.Lease?.Released, untilReleased: false);
        }
        else if (inChain)
        {
            // 同步：描述轮询随后按新描述重建，当前 Shell 回收前旧目录一直要用
            ScheduleCleanup(id, previous, target, TryLease()?.Released, untilReleased: true);
        }
        else if (inStoredChain)
        {
            // 本进程没在用它，站点在用（命令行装、或本节点的 Shell 落后）：描述版本 + 1，各节点（含同一安装根上的宿主）同步并重建
            change = await BumpStoredAsync(stored!);
            ScheduleCleanup(id, previous, target, null, untilReleased: false);
        }
        else
        {
            shells.DropPreviews(id);
            foreach (var child in children)
            {
                shells.DropPreviews(child);
            }

            ScheduleCleanup(id, previous, target, null, untilReleased: false);
        }

        var warnings = findings.Count(static f => f.Severity == PluginAuditSeverity.Warning);
        ThemingLog.ThemeInstalled(logger, id, metadata.Version, outcome, spooled.Source, warnings);
        return new ThemeInstallResult(true, outcome, id, version, target, sha256, signature, findings) { Uploaded = uploaded, Current = current, Shell = change };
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
            await pipeline.AuditAssembliesAsync(file, assemblyEntries, mainAssembly, install.Audit, findings, sharedCopies, cancellationToken);
        }

        if (manifest.Parent is { } parent && directory.Find(parent) is null)
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "parent-missing", $"缺失父级主题。请安装「{parent}」父级主题。"));
        }

        if (manifest.Requires.Plugins.Count > 0)
        {
            await plugins.RefreshAsync(cancellationToken);
            foreach (var (pluginId, pluginConstraint) in manifest.Requires.Plugins)
            {
                var candidates = plugins.Find(pluginId);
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

        if (directory.FindBundled(id) is { } bundled)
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
        var current = shells.Current.Descriptor;
        var next = current with { Version = current.Version + 1 };
        if (current.Theme is { Length: > 0 } activeTheme)
        {
            await plugins.RefreshAsync(cancellationToken);
            var resolution = ThemeRequirementResolver.Resolve(current, activeTheme, directory, plugins, enablePlugins: false);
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
        var change = await ShellSwitch.ApplyAsync(shells, descriptors, next, cancellationToken);
        if (change.Kind == ShellChangeKind.BuildFailed)
        {
            return (change, new PluginAuditFinding(PluginAuditSeverity.Error, "build-failed", $"主题升级失败。主题 {themeId} 的新版本让 Shell 构建失败（{change.Step}）：{change.Message}"), null);
        }
        if (change.Kind == ShellChangeKind.Conflict && shells.Current.Registries.Get<ThemeExtensionRegistry>().Chain
                .Any(theme => theme.Id == themeId && !string.Equals(theme.Directory, target, StringComparison.Ordinal)))
        {
            return (change, new PluginAuditFinding(PluginAuditSeverity.Error, "conflict", $"主题升级失败。站点描述发生冲突，当前 Shell 尚未换上新主题：{change.Message}"), null);
        }

        return (change, null, lease);
    }

    /// <summary>删除：先去掉指针（主题立刻看不见），再丢预览、卸程序集上下文、尽力删目录（删不掉的启动时清）、删共享存储的行、按需删数据。</summary>
    private async Task<PluginUninstallResult> DeleteCoreAsync(string themeId, bool deleteData, bool fromSync, CancellationToken cancellationToken)
    {
        var root = directory.InstallRoot!;
        var themeDirectory = Path.Combine(root, themeId);
        if (!ThemeManifest.IsValidId(themeId) || !Directory.Exists(themeDirectory) || ThemeDirectory.ReadPointer(themeDirectory) is null)
        {
            return directory.FindBundled(themeId) is not null
                ? new PluginUninstallResult(false, $"主题 {themeId} 是随部署的，不能删除", "bundled")
                : new PluginUninstallResult(false, "请求的主题不存在。", "not-installed");
        }

        var (active, ancestors) = await ActiveThemesAsync(cancellationToken);
        if (active.Contains(themeId))
        {
            return new PluginUninstallResult(false, $"主题 {themeId} 是当前主题：先启用别的主题再删除。", "active");
        }

        if (ancestors.Contains(themeId))
        {
            return new PluginUninstallResult(false, "您不能删除有已启用子主题的主题。", "parent-of-active");
        }

        var children = ChildrenOf(themeId);
        var pointer = Path.Combine(themeDirectory, ThemeDirectory.CurrentFileName);
        if (await RetryPointerAsync(() => File.Delete(pointer)) is { } stuck)
        {
            return new PluginUninstallResult(false, $"无法完全移除主题 {themeId}。{stuck}", "locked");
        }

        shells.DropPreviews(themeId);
        foreach (var child in children)
        {
            shells.DropPreviews(child);
        }

        loader.Release(themeId);
        if (!pipeline.TryDeleteDirectory(themeDirectory))
        {
            ThemingLog.ThemeCleanupDeferred(logger, themeId, themeDirectory, "被占用");
        }

        if (!fromSync && packages is not null)
        {
            try
            {
                await packages.RemoveAsync(themeId, cancellationToken: cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ThemingLog.ThemePackageStoreFailed(logger, themeId, ex.Message);
            }
        }

        if (deleteData)
        {
            foreach (var eraser in erasers)
            {
                try
                {
                    await eraser.EraseAsync(themeId, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ThemingLog.ThemeEraseFailed(logger, themeId, ex.Message);
                }
            }
        }

        _available.TryRemove(themeId, out _);
        ThemingLog.ThemeDeleted(logger, themeId, deleteData);
        return new PluginUninstallResult(true, null);
    }

    /// <summary>当前主题（当前 Shell 的与库里描述的，其他节点可能刚切过）与它们链上的祖先。</summary>
    private async Task<(HashSet<string> Active, HashSet<string> Ancestors)> ActiveThemesAsync(CancellationToken cancellationToken)
    {
        var heads = new HashSet<string>(StringComparer.Ordinal);
        if (shells.IsReady && shells.Current.Descriptor.Theme is { Length: > 0 } serving)
        {
            heads.Add(serving);
        }

        if (await LoadStoredAsync(cancellationToken) is { Theme: { Length: > 0 } stored })
        {
            heads.Add(stored);   // 没装站点、读不了：只看当前 Shell
        }

        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var head in heads)
        {
            foreach (var ancestor in directory.ChainIds(head).Skip(1))
            {
                ancestors.Add(ancestor);
            }
        }

        return (heads, ancestors);
    }

    /// <summary>库里的站点描述；没有存储、还没装站点或读不了为 <see langword="null"/>。</summary>
    private async Task<ShellDescriptor?> LoadStoredAsync(CancellationToken cancellationToken)
    {
        if (descriptors is null)
        {
            return null;
        }

        try
        {
            return await descriptors.LoadAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThemingLog.ThemePackageStoreFailed(logger, "*", ex.Message);
            return null;
        }
    }

    /// <summary>只把库里描述的版本 + 1（本进程不重建）：别的进程轮询到就同步主题包、按新文件重建。</summary>
    private async Task<ShellChangeResult> BumpStoredAsync(ShellDescriptor stored)
    {
        var next = stored with { Version = stored.Version + 1 };
        try
        {
            await descriptors!.SaveAsync(next, CancellationToken.None);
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
        [.. directory.List().Where(t => t.Id != themeId && directory.ChainIds(t.Id).Contains(themeId, StringComparer.Ordinal)).Select(static t => t.Id)];

    private ThemeShellLease? TryLease()
    {
        if (!shells.IsReady)
        {
            return null;
        }

        try
        {
            return shells.Current.Services.GetService<ThemeShellLease>();
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>原子换 <c>{id}/current</c>：写临时文件再覆盖移动（被占用时重试，见 <see cref="RetryPointerAsync"/>）。换上了返回 <see langword="null"/>，否则返回原因（临时文件已删）。</summary>
    private static async Task<string?> TryWritePointerAsync(string themeDirectory, string versionName)
    {
        var pointer = Path.Combine(themeDirectory, ThemeDirectory.CurrentFileName);
        var temp = Path.Combine(themeDirectory, $".{ThemeDirectory.CurrentFileName}.{Guid.NewGuid():N}.tmp");
        try
        {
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

            pipeline.TryDeleteDirectory(target);
            return null;
        }

        var pointer = Path.Combine(themeDirectory, ThemeDirectory.CurrentFileName);
        if (await RetryPointerAsync(() => File.Delete(pointer)) is { } stuck)
        {
            return stuck;
        }

        pipeline.TryDeleteDirectory(themeDirectory);
        return null;
    }

    private async Task<bool> ConfirmsRemovalAsync(InstalledPackageInfo info, CancellationToken cancellationToken)
    {
        if (packages is not IThemePackageSyncHistory history)
        {
            return false;
        }

        try
        {
            var path = Path.Combine(directory.InstallRoot!, info.Id, StoredMarkerFileName);
            if (!File.Exists(path))
            {
                return false;
            }

            var marker = await File.ReadAllTextAsync(path, cancellationToken);
            var parts = marker.Split(' ');
            return parts.Length == 2 && Guid.TryParseExact(parts[0], "N", out var generation)
                && string.Equals(info.Sha256, parts[1], StringComparison.OrdinalIgnoreCase)
                && await history.WasRemovedAsync(info.Id, generation, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThemingLog.ThemePackageStoreFailed(logger, info.Id, ex.Message);
            return false;
        }
    }

    /// <summary>仅给共享库确认的这份包写安装标识。旧格式标记会在下次正向同步时升级。</summary>
    private async Task MarkStoredAsync(string themeDirectory, InstalledPackageInfo info, bool observed, CancellationToken cancellationToken)
    {
        var path = Path.Combine(themeDirectory, StoredMarkerFileName);
        try
        {
            if (observed && packages is IThemePackageSyncHistory history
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
            ThemingLog.ThemeStoredMarkerFailed(logger, info.Id, ex.Message);
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ThemingLog.ThemeStoredMarkerFailed(logger, info.Id, ex.Message);
        }
    }

    /// <summary>多实例：包存一份到共享存储，再删掉同 ID 的旧版本行（先存后删：别的节点同步时不会看到「这个主题没了」）。返回包是否存进去了（没有存储或关着同步为 <see langword="false"/>）。</summary>
    private async Task<bool> SaveToStoreAsync(SpooledPackage spooled, InstalledPackageInfo metadata, CancellationToken cancellationToken)
    {
        if (packages is null || !pluginOptions.Value.SyncPackages)
        {
            return false;
        }

        var saved = false;
        try
        {
            await using (var content = spooled.OpenRead())
            {
                await packages.SaveAsync(new StoredPackageInfo(metadata.Id, metadata.Version, metadata.Sha256, metadata.Source, metadata.Signer, metadata.Fingerprint, metadata.InstalledAt, content.Length), content, cancellationToken);
            }

            saved = true;
            foreach (var row in (await packages.ListAsync(cancellationToken)).Where(r => r.Id == metadata.Id && r.Version != metadata.Version))
            {
                await packages.RemoveAsync(metadata.Id, row.Version, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThemingLog.ThemePackageStoreFailed(logger, metadata.Id, ex.Message);
        }

        return saved;
    }

    /// <summary>换上失败后把共享存储换回旧包（旧版本目录里有包副本与 install.json）；原来没装就删掉新行。</summary>
    private async Task RestoreStoreAsync(string themeId, string failedVersion, string? previous, CancellationToken cancellationToken)
    {
        if (packages is null || !pluginOptions.Value.SyncPackages)
        {
            return;
        }

        try
        {
            var info = previous is null ? null : pipeline.ReadMetadata(previous);
            var copy = previous is null ? null : Path.Combine(previous, PackagePipeline.PackageCopyFileName);
            if (info is not null && copy is not null && File.Exists(copy))
            {
                await using var content = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
                await packages.SaveAsync(new StoredPackageInfo(info.Id, info.Version, info.Sha256, info.Source, info.Signer, info.Fingerprint, info.InstalledAt, content.Length), content, cancellationToken);
            }

            if (info is null || info.Version != failedVersion)
            {
                await packages.RemoveAsync(themeId, failedVersion, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThemingLog.ThemePackageStoreFailed(logger, themeId, ex.Message);
        }
    }

    /// <summary>
    /// 旧版本目录的善后（后台进行）：等 <paramref name="waitFor"/>（本进程旧 Shell 的租约释放），再等一段宽限期（同一安装根上的其他进程——命令行与宿主——
    /// 轮询到新描述、旧 Shell 停服务并排空请求；预览 Shell 排空也在这段里），然后在锁里确认它不是生效的那份、改名成点开头的目录（不再可见），
    /// 卸掉不是从 <paramref name="keep"/> 加载的程序集上下文，最后删掉。<paramref name="untilReleased"/> 时一直等到租约释放；超时就不删（旧 Shell 可能还在用），留到启动时清。
    /// 进程在这之前退出（命令行）也一样留到宿主下次启动时清。
    /// </summary>
    private void ScheduleCleanup(string themeId, string? previous, string keep, Task? waitFor, bool untilReleased)
    {
        var stopping = _stopping.Token;
        var shell = shellOptions.Value;
        var timeout = shell.StopTimeout + shell.DrainTimeout + TimeSpan.FromMinutes(1);
        var poll = descriptors is not null && shell.DescriptorPollInterval > TimeSpan.Zero ? shell.DescriptorPollInterval : TimeSpan.Zero;
        var grace = poll + shell.StopTimeout + shell.DrainTimeout;
        _ = Task.Run(
            async () =>
            {
                try
                {
                    if (waitFor is not null)
                    {
                        try
                        {
                            await (untilReleased ? waitFor.WaitAsync(stopping) : waitFor.WaitAsync(timeout, time, stopping));
                        }
                        catch (TimeoutException)
                        {
                            if (previous is not null)
                            {
                                ThemingLog.ThemeCleanupDeferred(logger, themeId, previous, "旧 Shell 没有按时回收");
                            }

                            return;
                        }
                    }

                    await Task.Delay(grace, time, stopping);
                    string? retired = null;
                    await _gate.WaitAsync(stopping);
                    try
                    {
                        var currentDirectory = directory.CurrentDirectory(themeId);
                        loader.Release(themeId, currentDirectory ?? keep);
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
                                ThemingLog.ThemeCleanupDeferred(logger, themeId, previous, ex.Message);
                            }
                        }
                    }
                    finally
                    {
                        _gate.Release();
                    }

                    if (retired is not null && !pipeline.TryDeleteDirectory(retired))
                    {
                        ThemingLog.ThemeCleanupDeferred(logger, themeId, retired, "被占用");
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
            },
            CancellationToken.None);
    }

    /// <summary>启动时（第一次同步、Shell 就绪之前）清安装根：没有指针的 ID 目录、不是指针指向的版本目录与文件（<see cref="StoredMarkerFileName"/> 留着）、过期的暂存。</summary>
    private void CleanupAtStartup()
    {
        if (shells.IsReady || directory.InstallRoot is not { } root || !Directory.Exists(root) || Interlocked.Exchange(ref _cleaned, 1) != 0)
        {
            return;
        }

        PurgePending();
        foreach (var themeDirectory in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(themeDirectory);
            if (!ThemeManifest.IsValidId(name))
            {
                continue;
            }

            if (ThemeDirectory.ReadPointer(themeDirectory) is not { } pointer)
            {
                pipeline.TryDeleteDirectory(themeDirectory);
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
                    pipeline.TryDeleteDirectory(entry);
                }
                else
                {
                    TryDeleteFile(entry);
                }
            }
        }
    }

    private string? PendingRoot => directory.InstallRoot is { } root ? Path.Combine(root, PendingDirectoryName) : null;

    /// <summary>暂存上传的包：<c>.pending/{id}.nupkg</c> 与 <c>.pending/{id}.json</c>（选项、来源、哈希、时间）。</summary>
    private string? KeepPending(SpooledPackage spooled, ThemeInstallOptions install, InstallRequest request)
    {
        if (PendingRoot is not { } pendingRoot)
        {
            return null;
        }

        var pendingId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(pendingRoot);
        File.Copy(spooled.FilePath, Path.Combine(pendingRoot, pendingId + ".nupkg"), overwrite: true);
        var info = new PendingPackageInfo
        {
            CreatedAt = time.GetUtcNow(),
            Source = spooled.Source,
            Sha256 = spooled.Sha256!,
            Force = install.Force,
            Audit = install.Audit,
            AllowAssembly = install.AllowAssembly,
            RequiredId = request.RequiredId,
            PackageId = request.PackageId,
        };
        File.WriteAllText(Path.Combine(pendingRoot, pendingId + ".json"), JsonSerializer.Serialize(info, PendingJsonContext.Default.PendingPackageInfo));
        return pendingId;
    }

    private (PendingPackageInfo Info, string PackagePath)? ReadPending(string pendingId)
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
            return JsonSerializer.Deserialize(File.ReadAllText(json), PendingJsonContext.Default.PendingPackageInfo) is { } info ? (info, package) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool DeletePending(string pendingId)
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

    /// <summary>删掉过期的暂存（每次安装、替换、丢弃前都清一遍）。</summary>
    private void PurgePending()
    {
        if (PendingRoot is not { } pendingRoot || !Directory.Exists(pendingRoot))
        {
            return;
        }

        var now = time.GetUtcNow();
        foreach (var json in Directory.EnumerateFiles(pendingRoot, "*.json"))
        {
            var pendingId = Path.GetFileNameWithoutExtension(json);
            var info = ReadPending(pendingId)?.Info;
            if (info is null || now - info.CreatedAt > PendingLifetime)
            {
                DeletePending(pendingId);
            }
        }

        // 只剩包没有说明的（写到一半）：按文件时间算
        foreach (var package in Directory.EnumerateFiles(pendingRoot, "*.nupkg"))
        {
            if (!File.Exists(Path.ChangeExtension(package, ".json")) && now - new DateTimeOffset(File.GetLastWriteTimeUtc(package), TimeSpan.Zero) > PendingLifetime)
            {
                TryDeleteFile(package);
            }
        }
    }

    private static bool IsPendingId(string pendingId) => pendingId.Length == 32 && pendingId.All(char.IsAsciiHexDigitLower);

    private static void TryDeleteFile(string path) => Kernel.IO.FileCleanup.TryDeleteFile(path);

    /// <summary>一次安装的来历：从源装时要求的主题 ID 与包 ID、是否来自共享存储（同步）、沿用的安装时间。</summary>
    private sealed record InstallRequest(string? RequiredId = null, string? PackageId = null, bool FromStore = false, DateTimeOffset? InstalledAt = null, SemanticVersion? UpgradeTarget = null);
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
}

/// <summary>暂存说明的序列化上下文。</summary>
[JsonSerializable(typeof(PendingPackageInfo))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class PendingJsonContext : JsonSerializerContext;
