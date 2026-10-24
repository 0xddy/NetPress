using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Shells;
using NetPress.Plugins;
using NuGet.Common;
using NuGet.Packaging;
using NuGet.Packaging.Signing;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;

namespace NetPress.Kernel.Plugins;

/// <summary>审计发现的严重程度。</summary>
public enum PluginAuditSeverity
{
    /// <summary>仅供参考。</summary>
    Info,

    /// <summary>可以继续安装，但要知道。</summary>
    Warning,

    /// <summary>默认阻止安装（<see cref="PluginInstallOptions.Force"/> 可越过）。</summary>
    Error,
}

/// <summary>一条审计发现。</summary>
/// <param name="Severity">严重程度。</param>
/// <param name="Code">代码：<c>host-version</c>、<c>dependency-missing</c>、<c>dependency-version</c>、<c>conflict</c>、<c>sdk-version</c>、<c>shared-copy</c>、<c>vulnerability</c>、<c>signature</c>、<c>hash</c>、<c>manifest</c>、<c>layout</c>、<c>too-large</c>、<c>runtime-install-disabled</c>、<c>audit-unavailable</c>。</param>
/// <param name="Message">说明。</param>
public sealed record PluginAuditFinding(PluginAuditSeverity Severity, string Code, string Message);

/// <summary>包签名信息。</summary>
/// <param name="Subject">签名证书的主题。</param>
/// <param name="Fingerprint">证书 SHA-256 指纹（小写十六进制）。</param>
/// <param name="Timestamp">签名时间戳；没有为 <see langword="null"/>。</param>
/// <param name="Trusted">指纹在 <c>Plugins:TrustedSigners</c> 里。</param>
/// <param name="ChainValid">证书链校验通过（离线环境可能为 <see langword="false"/>）。</param>
public sealed record PluginSignatureInfo(string Subject, string Fingerprint, DateTimeOffset? Timestamp, bool Trusted, bool ChainValid);

/// <summary>安装选项。</summary>
public sealed class PluginInstallOptions
{
    /// <summary>期望的包文件 SHA-256（十六进制，大小写不限）；给了就比对。</summary>
    public string? ExpectedSha256 { get; set; }

    /// <summary>越过审计里的错误（宿主版本、依赖、冲突、漏洞）继续安装。签名与哈希的错误不能越过。</summary>
    public bool Force { get; set; }

    /// <summary>是否查 NuGet 漏洞库（要配置了插件源）。</summary>
    public bool Audit { get; set; } = true;

    /// <summary>从插件源安装时只用这个源（名字）；空为全部源。</summary>
    public string? Source { get; set; }
}

/// <summary>安装结果。</summary>
/// <param name="Succeeded">是否已落盘。</param>
/// <param name="Id">插件 ID；清单没解析出来为 <see langword="null"/>。</param>
/// <param name="Version">版本。</param>
/// <param name="Directory">解包目录。</param>
/// <param name="Sha256">包文件的 SHA-256。</param>
/// <param name="Signature">签名信息；未签名为 <see langword="null"/>。</param>
/// <param name="Findings">审计发现（成功时也可能有警告）。</param>
/// <param name="Replaced">同版本原来已装着，被覆盖了。</param>
public sealed record PluginInstallResult(bool Succeeded, string? Id, SemanticVersion? Version, string? Directory, string? Sha256, PluginSignatureInfo? Signature, IReadOnlyList<PluginAuditFinding> Findings, bool Replaced)
{
    /// <summary>错误级的发现。</summary>
    public IEnumerable<PluginAuditFinding> Errors => Findings.Where(static f => f.Severity == PluginAuditSeverity.Error);
}

/// <summary>卸载结果。</summary>
/// <param name="Succeeded">是否删除了包。</param>
/// <param name="Message">失败原因；成功为 <see langword="null"/>。</param>
/// <param name="Code">机器可读的失败码：<c>immutable</c>、<c>install-directory</c>、<c>not-installed</c>、<c>enabled</c>。</param>
public sealed record PluginUninstallResult(bool Succeeded, string? Message, string? Code = null);

/// <summary>插件源里的一个包。</summary>
/// <param name="Id">包 ID。</param>
/// <param name="Version">最新版本。</param>
/// <param name="Title">标题。</param>
/// <param name="Description">描述。</param>
/// <param name="Authors">作者。</param>
/// <param name="Source">来自哪个源。</param>
public sealed record PluginPackageInfo(string Id, string Version, string? Title, string? Description, string? Authors, string Source);

/// <summary>已安装包的元数据（<c>install.json</c>）。</summary>
public sealed class InstalledPackageInfo
{
    /// <summary>插件 ID。</summary>
    public string Id { get; set; } = "";

    /// <summary>版本。</summary>
    public string Version { get; set; } = "";

    /// <summary>包文件的 SHA-256。</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>安装时间。</summary>
    public DateTimeOffset InstalledAt { get; set; }

    /// <summary>来源：上传为 <c>upload</c>，否则插件源的名字。</summary>
    public string Source { get; set; } = "upload";

    /// <summary>签名证书主题；未签名为 <see langword="null"/>。</summary>
    public string? Signer { get; set; }

    /// <summary>签名证书指纹；未签名为 <see langword="null"/>。</summary>
    public string? Fingerprint { get; set; }

    /// <summary>解包目录（不写进文件，读出来时填）。</summary>
    /// <summary>包的 NuGet ID（nuspec 的 id）；SDK 打的包等于插件 ID，手工打的可能不同，更新检查按它问源。没有 nuspec 为 <see langword="null"/>。</summary>
    public string? PackageId { get; set; }

    [JsonIgnore]
    public string Directory { get; set; } = "";
}

/// <summary><c>install.json</c> 的序列化上下文。</summary>
[JsonSerializable(typeof(InstalledPackageInfo))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
internal sealed partial class InstalledPackageJsonContext : JsonSerializerContext;

/// <summary>
/// 插件包安装器：上传或从插件源取 nupkg → 哈希与签名 → 清单 → 审计（宿主版本、依赖、冲突、SDK 版本、共享程序集副本、漏洞库）→
/// 解包到 <c>{Plugins:InstallDirectory}/{id}/{version}/</c>（主程序集与私有依赖平铺在根，<c>wwwroot</c> 等原样）→ 刷新插件目录。
/// 安装不等于启用：启用走站点描述（<c>plugin enable</c> / 管理 API）。
/// </summary>
public interface IPluginInstaller
{
    /// <summary>安装一个上传的包。</summary>
    /// <param name="package">nupkg 内容。</param>
    /// <param name="options">选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<PluginInstallResult> InstallAsync(Stream package, PluginInstallOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>从插件源安装。</summary>
    /// <param name="packageId">包 ID（NuGet 的，不是插件 ID）。</param>
    /// <param name="version">版本；空为最新稳定版（没有稳定版就最新预览版）。</param>
    /// <param name="options">选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<PluginInstallResult> InstallAsync(string packageId, string? version = null, PluginInstallOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>在配置的插件源里搜索。</summary>
    /// <param name="query">关键词。</param>
    /// <param name="take">最多几条。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包列表。</returns>
    Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take = 20, CancellationToken cancellationToken = default);

    /// <summary>删除已安装的包（某个版本或全部版本），不删数据。已启用的不能删，先停用。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="version">版本；空为全部版本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<PluginUninstallResult> UninstallAsync(string pluginId, SemanticVersion? version = null, CancellationToken cancellationToken = default);

    /// <summary>卸载：先临时加载入口类调用 <see cref="Plugin.OnUninstallingAsync"/>（给它当前 Shell 的作用域），再删包；<paramref name="deleteData"/> 时核心再删掉它的文档存储、设置与激活状态。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="version">版本；空为全部版本。</param>
    /// <param name="deleteData">是否删除数据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<PluginUninstallResult> UninstallAsync(string pluginId, SemanticVersion? version, bool deleteData, CancellationToken cancellationToken = default);

    /// <summary>列出插件源上某个包的全部版本（每个版本一条，带来源名）。</summary>
    /// <param name="packageId">包 ID（= 插件 ID）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>版本列表；源不可用的跳过。</returns>
    Task<IReadOnlyList<PluginPackageInfo>> VersionsAsync(string packageId, CancellationToken cancellationToken = default);

    /// <summary>多实例：把共享存储里有、本地没有的包解到安装目录（不可变部署模式或没有共享存储时什么都不做）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>这次同步下来的包（<c>id@version</c>）。</returns>
    Task<IReadOnlyList<string>> SyncAsync(CancellationToken cancellationToken = default);

    /// <summary>已安装的包（读各目录的 <c>install.json</c>）。</summary>
    /// <returns>列表。</returns>
    IReadOnlyList<InstalledPackageInfo> Installed();
}

/// <inheritdoc cref="IPluginInstaller"/>
public sealed class PluginInstaller(IOptions<PluginOptions> options, IPluginCatalog catalog, IShellDescriptorStore descriptors, TimeProvider time, ILogger<PluginInstaller> logger, PluginLoader loader, ShellHost shells, IEnumerable<IPluginDataEraser> erasers, IPluginPackageStore? packages = null) : IPluginInstaller
{
    private const string ManifestEntry = "plugin.json";
    private const string MetadataFile = "install.json";
    private const string PackageCopy = "package.nupkg";
    private static readonly string HostSdkName = typeof(Plugin).Assembly.GetName().Name!;
    private static readonly Version HostSdkVersion = typeof(Plugin).Assembly.GetName().Version!;
    private static readonly HashSet<string> SkippedRootEntries = new(StringComparer.OrdinalIgnoreCase) { "_rels", "package", "[Content_Types].xml", ".signature.p7s" };

    /// <inheritdoc />
    public async Task<PluginInstallResult> InstallAsync(Stream package, PluginInstallOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        options ??= new PluginInstallOptions();
        return await InstallCoreAsync(package, "upload", options, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PluginInstallResult> InstallAsync(string packageId, string? version = null, PluginInstallOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        options ??= new PluginInstallOptions();
        var sources = Sources(options.Source);
        if (sources.Count == 0)
        {
            return Failed("source", options.Source is null ? "没有配置插件源（Plugins:Sources）" : $"没有名为 {options.Source} 的插件源");
        }

        using var cache = new SourceCacheContext();
        foreach (var source in sources)
        {
            try
            {
                var repository = Repository.Factory.GetCoreV3(source.Url);
                var finder = await repository.GetResourceAsync<FindPackageByIdResource>(cancellationToken);
                if (finder is null)
                {
                    continue;
                }

                var versions = (await finder.GetAllVersionsAsync(packageId, cache, NullLogger.Instance, cancellationToken)).ToList();
                if (versions.Count == 0)
                {
                    continue;
                }

                NuGetVersion chosen;
                if (version is { Length: > 0 })
                {
                    if (!NuGetVersion.TryParse(version, out var wanted) || !versions.Contains(wanted))
                    {
                        continue;
                    }

                    chosen = wanted;
                }
                else
                {
                    chosen = versions.Where(static v => !v.IsPrerelease).DefaultIfEmpty().Max() ?? versions.Max()!;
                }

                var temp = Path.Combine(Path.GetTempPath(), "netpress", "packages", $"{packageId}.{chosen}.{Guid.NewGuid():N}.nupkg");
                Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
                try
                {
                    await using (var file = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous))
                    {
                        if (!await finder.CopyNupkgToStreamAsync(packageId, chosen, file, cache, NullLogger.Instance, cancellationToken))
                        {
                            continue;
                        }

                        file.Position = 0;
                        return await InstallCoreAsync(file, source.Name, options, cancellationToken);
                    }
                }
                finally
                {
                    TryDelete(temp);
                }
            }
            catch (Exception ex) when (ex is NuGetProtocolException or HttpRequestException or IOException or InvalidOperationException)
            {
                PluginLog.PluginSourceFailed(logger, source.Name, ex.Message);
            }
        }

        return Failed("not-found", version is null ? $"插件源里没有 {packageId}" : $"插件源里没有 {packageId} {version}");
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take = 20, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var results = new List<PluginPackageInfo>();
        foreach (var source in Sources(null))
        {
            try
            {
                var repository = Repository.Factory.GetCoreV3(source.Url);
                var search = await repository.GetResourceAsync<PackageSearchResource>(cancellationToken);
                if (search is null)
                {
                    continue;
                }

                foreach (var package in await search.SearchAsync(query, new SearchFilter(includePrerelease: true), 0, Math.Clamp(take, 1, 100), NullLogger.Instance, cancellationToken))
                {
                    results.Add(new PluginPackageInfo(package.Identity.Id, package.Identity.Version.ToNormalizedString(), package.Title, package.Description, package.Authors, source.Name));
                }
            }
            catch (Exception ex) when (ex is NuGetProtocolException or HttpRequestException or IOException or InvalidOperationException)
            {
                PluginLog.PluginSourceFailed(logger, source.Name, ex.Message);
            }
        }

        return results;
    }

    /// <inheritdoc />
    public Task<PluginUninstallResult> UninstallAsync(string pluginId, SemanticVersion? version = null, CancellationToken cancellationToken = default)
        => UninstallAsync(pluginId, version, deleteData: false, cancellationToken);

    /// <inheritdoc />
    public async Task<PluginUninstallResult> UninstallAsync(string pluginId, SemanticVersion? version, bool deleteData, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        if (!options.Value.AllowRuntimeInstall)
        {
            return new PluginUninstallResult(false, "不可变部署模式（Plugins:AllowRuntimeInstall=false）：不能删除预置的插件包", "immutable");
        }

        if (options.Value.InstallDirectory is not { Length: > 0 } root)
        {
            return new PluginUninstallResult(false, "没有配置安装目录（Plugins:InstallDirectory）", "install-directory");
        }

        var pluginDirectory = Path.Combine(root, pluginId);
        var target = version is null ? pluginDirectory : Path.Combine(pluginDirectory, version.ToNormalizedString());
        if (!Directory.Exists(target))
        {
            return new PluginUninstallResult(false, version is null ? $"没有安装 {pluginId}" : $"没有安装 {pluginId} {version}", "not-installed");
        }

        // PluginRef 是结构体：FirstOrDefault 找不到会给 default，所以这里按字段判断而不是 is { }
        var current = await descriptors.LoadAsync(cancellationToken);
        foreach (var enabled in current?.Plugins ?? [])
        {
            if (enabled.Id == pluginId && (version is null || enabled.Version == version))
            {
                return new PluginUninstallResult(false, $"插件 {pluginId} {enabled.Version} 已启用，先停用再卸载", "enabled");
            }
        }

        // 卸载回调：临时加载入口类（不进 Shell、不配置），给它当前 Shell 的作用域，让插件自己收拾（删表、清缓存）
        await catalog.RefreshAsync(cancellationToken);
        var descriptor = catalog.Find(pluginId).FirstOrDefault(d => d.Origin == PluginOrigin.Installed && (version is null || d.Version == version));
        if (descriptor is not null && shells.IsReady)
        {
            LoadedPlugin? loaded = null;
            try
            {
                loaded = loader.Acquire(descriptor, []);
                var instance = loaded.CreateInstance();
                await using var scope = shells.Current.CreateScope();
                var context = new PluginLifecycleContext { Plugin = new PluginContext(descriptor.Id, descriptor.Version, descriptor.Directory, IsBuiltIn: false), Services = scope.ServiceProvider, DeleteData = deleteData, CancellationToken = cancellationToken };
                await instance.OnUninstallingAsync(context, deleteData);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PluginLog.UninstallCallbackFailed(logger, pluginId, ex);
            }
            finally
            {
                if (loaded is not null)
                {
                    loader.Release(loaded);
                }
            }
        }

        Directory.Delete(target, recursive: true);
        if (version is not null && Directory.Exists(pluginDirectory) && !Directory.EnumerateFileSystemEntries(pluginDirectory).Any())
        {
            Directory.Delete(pluginDirectory);
        }

        if (packages is not null)
        {
            try
            {
                await packages.RemoveAsync(pluginId, version?.ToNormalizedString(), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PluginLog.PackageStoreFailed(logger, pluginId, ex.Message);
            }
        }

        if (deleteData)
        {
            foreach (var eraser in erasers)
            {
                await eraser.EraseAsync(pluginId, cancellationToken);
            }
        }

        await catalog.RefreshAsync(cancellationToken);
        var removed = version?.ToNormalizedString() ?? "*";
        PluginLog.PluginUninstalled(logger, pluginId, removed);
        return new PluginUninstallResult(true, null);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PluginPackageInfo>> VersionsAsync(string packageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        var results = new List<PluginPackageInfo>();
        using var cache = new SourceCacheContext();
        foreach (var source in Sources(null))
        {
            try
            {
                var repository = Repository.Factory.GetCoreV3(source.Url);
                var finder = await repository.GetResourceAsync<FindPackageByIdResource>(cancellationToken);
                if (finder is null)
                {
                    continue;
                }

                foreach (var found in await finder.GetAllVersionsAsync(packageId, cache, NullLogger.Instance, cancellationToken))
                {
                    results.Add(new PluginPackageInfo(packageId, found.ToNormalizedString(), null, null, null, source.Name));
                }
            }
            catch (Exception ex) when (ex is NuGetProtocolException or HttpRequestException or IOException or InvalidOperationException)
            {
                PluginLog.PluginSourceFailed(logger, source.Name, ex.Message);
            }
        }

        return results;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> SyncAsync(CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        if (packages is null || !settings.SyncPackages || !settings.AllowRuntimeInstall || settings.InstallDirectory is not { Length: > 0 } root)
        {
            return [];
        }

        var synced = new List<string>();
        IReadOnlyList<StoredPackageInfo> stored;
        try
        {
            stored = await packages.ListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PluginLog.PackageStoreFailed(logger, "*", ex.Message);   // 没装站点、表还没建
            return [];
        }

        foreach (var info in stored)
        {
            var directory = Path.Combine(root, info.Id, info.Version);
            if (File.Exists(Path.Combine(directory, MetadataFile)))
            {
                continue;
            }

            try
            {
                await using var content = await packages.OpenAsync(info.Id, info.Version, cancellationToken);
                if (content is null)
                {
                    continue;
                }

                var result = await InstallCoreAsync(content, info.Source, new PluginInstallOptions { ExpectedSha256 = info.Sha256, Force = true, Audit = false }, cancellationToken, fromStore: true);
                if (result.Succeeded)
                {
                    synced.Add($"{info.Id}@{info.Version}");
                }
                else
                {
                    PluginLog.PackageSyncFailed(logger, info.Id, info.Version, result.Findings.Count > 0 ? result.Findings[^1].Message : "未知原因");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PluginLog.PackageSyncFailed(logger, info.Id, info.Version, ex.Message);
            }
        }

        if (synced.Count > 0)
        {
            PluginLog.PackagesSynced(logger, synced.Count);
        }

        return synced;
    }

    /// <inheritdoc />
    public IReadOnlyList<InstalledPackageInfo> Installed()
    {
        if (options.Value.InstallDirectory is not { Length: > 0 } root || !Directory.Exists(root))
        {
            return [];
        }

        var list = new List<InstalledPackageInfo>();
        foreach (var metadata in Directory.EnumerateFiles(root, MetadataFile, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            try
            {
                using var stream = File.OpenRead(metadata);
                if (JsonSerializer.Deserialize(stream, InstalledPackageJsonContext.Default.InstalledPackageInfo) is { } info)
                {
                    info.Directory = Path.GetDirectoryName(metadata)!;
                    list.Add(info);
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                PluginLog.InstalledPluginInvalid(logger, metadata, ex.Message);
            }
        }

        return list;
    }

    private static PluginInstallResult Failed(string code, string message, string? id = null, SemanticVersion? version = null, string? sha256 = null, PluginSignatureInfo? signature = null, IReadOnlyList<PluginAuditFinding>? findings = null)
    {
        var all = new List<PluginAuditFinding>(findings ?? []) { new(PluginAuditSeverity.Error, code, message) };
        return new PluginInstallResult(false, id, version, null, sha256, signature, all, false);
    }

    private async Task<PluginInstallResult> InstallCoreAsync(Stream package, string sourceName, PluginInstallOptions install, CancellationToken cancellationToken, bool fromStore = false)
    {
        var settings = options.Value;
        if (!settings.AllowRuntimeInstall && !fromStore)
        {
            return Failed("runtime-install-disabled", "不可变部署模式（Plugins:AllowRuntimeInstall=false）：不能安装插件，只能启停预置的插件");
        }

        if (settings.InstallDirectory is not { Length: > 0 } root)
        {
            return Failed("install-directory", "没有配置安装目录（Plugins:InstallDirectory）");
        }

        // 1. 落到临时文件、算哈希、限大小
        var temp = Path.Combine(Path.GetTempPath(), "netpress", "packages", $"upload-{Guid.NewGuid():N}.nupkg");
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        try
        {
            string sha256;
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous))
            using (var hash = IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await package.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    total += read;
                    if (total > settings.MaxPackageSize)
                    {
                        return Failed("too-large", $"包超过 {settings.MaxPackageSize / 1024 / 1024} MB");
                    }

                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }

                sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
            }

            if (install.ExpectedSha256 is { Length: > 0 } expected && !string.Equals(expected.Trim(), sha256, StringComparison.OrdinalIgnoreCase))
            {
                return Failed("hash", $"包的 SHA-256 是 {sha256}，与期望的 {expected} 不一致", sha256: sha256);
            }

            // 2. 清单与布局
            PluginManifest manifest;
            List<ZipArchiveEntry> libEntries;

            // 非 lib 的条目（wwwroot 等）按条目名记，不能记 ZipArchiveEntry：解包时是另一个 ZipArchive，对象不是同一批
            HashSet<string> extraEntries;
            string libPrefix;
            using (var zip = ZipFile.OpenRead(temp))
            {
                var manifestEntry = zip.Entries.FirstOrDefault(static e => string.Equals(e.FullName, ManifestEntry, StringComparison.OrdinalIgnoreCase));
                if (manifestEntry is null)
                {
                    return Failed("layout", "包的根目录里没有 plugin.json（不是用 NetPress.Plugin.Sdk 打的包？）", sha256: sha256);
                }

                try
                {
                    using var reader = new StreamReader(manifestEntry.Open());
                    manifest = PluginManifest.Parse(await reader.ReadToEndAsync(cancellationToken));
                }
                catch (PluginManifestException ex)
                {
                    return Failed("manifest", "清单不合法：" + string.Join("；", ex.Errors), sha256: sha256);
                }
                catch (JsonException ex)
                {
                    return Failed("manifest", "清单不是合法的 JSON：" + ex.Message, sha256: sha256);
                }

                var mainEntry = zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) && string.Equals(e.Name, manifest.Assembly, StringComparison.OrdinalIgnoreCase));
                if (mainEntry is null)
                {
                    return Failed("layout", $"包里没有主程序集 lib/*/{manifest.Assembly}", manifest.Id, SemanticVersion.Parse(manifest.Version), sha256);
                }

                libPrefix = mainEntry.FullName[..(mainEntry.FullName.IndexOf('/', 4) + 1)];   // lib/net10.0/
                libEntries = zip.Entries.Where(e => e.FullName.StartsWith(libPrefix, StringComparison.OrdinalIgnoreCase) && e.Name.Length > 0).ToList();
                extraEntries = new HashSet<string>(
                    zip.Entries.Where(e => e.Name.Length > 0 && !e.FullName.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) && !SkippedRootEntries.Contains(e.FullName.Split('/')[0]) && !e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase) && !string.Equals(e.FullName, ManifestEntry, StringComparison.OrdinalIgnoreCase)).Select(static e => e.FullName),
                    StringComparer.Ordinal);
            }

            var version = SemanticVersion.Parse(manifest.Version);
            var findings = new List<PluginAuditFinding>();

            // 3. 签名
            var signature = await VerifySignatureAsync(temp, settings, findings, cancellationToken);
            var packageId = await ReadPackageIdAsync(temp, cancellationToken);
            if (findings.Any(static f => f.Severity == PluginAuditSeverity.Error && f.Code == "signature"))
            {
                return new PluginInstallResult(false, manifest.Id, version, null, sha256, signature, findings, false);
            }

            // 4. 审计
            var sharedCopies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await AuditAsync(temp, manifest, libEntries.Select(static e => e.FullName).ToList(), libPrefix, install, settings, findings, sharedCopies, cancellationToken);
            if (!install.Force && findings.Any(static f => f.Severity == PluginAuditSeverity.Error))
            {
                return new PluginInstallResult(false, manifest.Id, version, null, sha256, signature, findings, false);
            }

            // 5. 解包：lib/{tfm}/… 平铺到根，其余原样；共享程序集的副本不解
            var target = Path.Combine(root, manifest.Id, version.ToNormalizedString());
            var replaced = Directory.Exists(target);
            if (replaced)
            {
                Directory.Delete(target, recursive: true);
            }

            Directory.CreateDirectory(target);
            var targetRoot = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
            using (var zip = ZipFile.OpenRead(temp))
            {
                foreach (var entry in zip.Entries)
                {
                    string relative;
                    if (entry.FullName.StartsWith(libPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        relative = entry.FullName[libPrefix.Length..];
                        if (sharedCopies.Contains(entry.FullName))
                        {
                            continue;
                        }
                    }
                    else if (string.Equals(entry.FullName, ManifestEntry, StringComparison.OrdinalIgnoreCase) || extraEntries.Contains(entry.FullName))
                    {
                        relative = entry.FullName;
                    }
                    else
                    {
                        continue;
                    }

                    if (entry.Name.Length == 0 || relative.Length == 0)
                    {
                        continue;
                    }

                    var destination = Path.GetFullPath(Path.Combine(target, relative.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destination.StartsWith(targetRoot, StringComparison.Ordinal))
                    {
                        Directory.Delete(target, recursive: true);
                        return Failed("layout", $"包里的路径 {entry.FullName} 跳出了目录", manifest.Id, version, sha256, signature, findings);
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    entry.ExtractToFile(destination, overwrite: true);
                }
            }

            File.Copy(temp, Path.Combine(target, PackageCopy), overwrite: true);
            var metadata = new InstalledPackageInfo
            {
                Id = manifest.Id,
                Version = version.ToNormalizedString(),
                Sha256 = sha256,
                InstalledAt = time.GetUtcNow(),
                Source = sourceName,
                Signer = signature?.Subject,
                Fingerprint = signature?.Fingerprint,
                PackageId = packageId,
            };
            await using (var metadataStream = new FileStream(Path.Combine(target, MetadataFile), FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(metadataStream, metadata, InstalledPackageJsonContext.Default.InstalledPackageInfo, cancellationToken);
            }

            // 多实例：包存一份到共享存储，别的节点同步
            if (packages is not null && !fromStore && settings.SyncPackages)
            {
                try
                {
                    await using var stored = File.OpenRead(temp);
                    await packages.SaveAsync(new StoredPackageInfo(metadata.Id, metadata.Version, sha256, sourceName, metadata.Signer, metadata.Fingerprint, metadata.InstalledAt, stored.Length), stored, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    PluginLog.PackageStoreFailed(logger, metadata.Id, ex.Message);
                }
            }

            await catalog.RefreshAsync(cancellationToken);
            var warnings = findings.Count(static f => f.Severity == PluginAuditSeverity.Warning);
            var installedVersion = version.ToNormalizedString();
            PluginLog.PluginInstalled(logger, manifest.Id, installedVersion, sourceName, warnings);
            return new PluginInstallResult(true, manifest.Id, version, target, sha256, signature, findings, replaced);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>读 nuspec 里的包 ID；没有 nuspec（手工拼的 zip）返回 <see langword="null"/>。</summary>
    private static async Task<string?> ReadPackageIdAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var reader = new PackageArchiveReader(path);
            return (await reader.GetIdentityAsync(cancellationToken)).Id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<PluginSignatureInfo?> VerifySignatureAsync(string path, PluginOptions settings, List<PluginAuditFinding> findings, CancellationToken cancellationToken)
    {
        try
        {
            using var reader = new PackageArchiveReader(path);
            if (!await reader.IsSignedAsync(cancellationToken))
            {
                if (settings.RequireSignedPackages)
                {
                    findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "signature", "包没有签名，而 Plugins:RequireSignedPackages 要求签名"));
                }

                return null;
            }

            var primary = await reader.GetPrimarySignatureAsync(cancellationToken);
            if (primary?.SignerInfo.Certificate is not { } certificate)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "signature", "包声明有签名，但读不到签名证书"));
                return null;
            }

            var fingerprint = Convert.ToHexStringLower(certificate.GetCertHash(System.Security.Cryptography.HashAlgorithmName.SHA256));
            var trusted = settings.TrustedSigners.Any(s => string.Equals(s.Replace(":", "", StringComparison.Ordinal), fingerprint, StringComparison.OrdinalIgnoreCase));
            var chainValid = false;
            try
            {
                var verifier = new PackageSignatureVerifier([new IntegrityVerificationProvider(), new SignatureTrustAndValidityVerificationProvider()]);
                var result = await verifier.VerifySignaturesAsync(reader, SignedPackageVerifierSettings.GetVerifyCommandDefaultPolicy(), cancellationToken);
                chainValid = result.IsValid;
                if (!chainValid)
                {
                    var reasons = string.Join("；", result.Results.SelectMany(static r => r.Issues).Where(static i => i.Level == NuGet.Common.LogLevel.Error).Select(static i => i.Message));
                    findings.Add(new PluginAuditFinding(settings.RequireSignedPackages ? PluginAuditSeverity.Error : PluginAuditSeverity.Warning, "signature", "签名证书链校验未通过：" + reasons));
                }
            }
            catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException or SignatureException)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "signature", "无法校验证书链：" + ex.Message));
            }

            if (settings.TrustedSigners.Count > 0 && !trusted)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "signature", $"签名者 {certificate.Subject}（{fingerprint}）不在受信任发布者列表里"));
            }

            return new PluginSignatureInfo(certificate.Subject, fingerprint, primary.Timestamps.Count > 0 ? primary.Timestamps[0].GeneralizedTime : null, trusted, chainValid);
        }
        catch (Exception ex) when (ex is SignatureException or InvalidDataException or IOException)
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "signature", "读取签名失败：" + ex.Message));
            return null;
        }
    }

    private async Task AuditAsync(string path, PluginManifest manifest, IReadOnlyList<string> libEntries, string libPrefix, PluginInstallOptions install, PluginOptions settings, List<PluginAuditFinding> findings, HashSet<string> sharedCopies, CancellationToken cancellationToken)
    {
        // 宿主版本
        if (manifest.Requires.TryGetValue("netpress", out var constraint) && VersionConstraint.TryParse(constraint, out var range) && range is not null && !VersionConstraint.Satisfies(range, NetPressVersion.Current))
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "host-version", $"要求 NetPress {constraint}，当前是 {NetPressVersion.Current}"));
        }

        // 依赖与冲突（看插件目录里有没有、站点描述里启用了什么）
        await catalog.RefreshAsync(cancellationToken);
        foreach (var (id, dependencyConstraint) in manifest.Dependencies)
        {
            var candidates = catalog.Find(id);
            if (candidates.Count == 0)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "dependency-missing", $"依赖的插件 {id} 没有安装"));
            }
            else if (VersionConstraint.TryParse(dependencyConstraint, out var dependencyRange) && dependencyRange is not null && !candidates.Any(c => VersionConstraint.Satisfies(dependencyRange, c.Version)))
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "dependency-version", $"依赖 {id} {dependencyConstraint}，装着的是 {string.Join("、", candidates.Select(static c => c.Version))}"));
            }
        }

        foreach (var (id, _) in manifest.OptionalDependencies)
        {
            if (catalog.Find(id).Count == 0)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Info, "optional-dependency-missing", $"可选依赖 {id} 没有安装，相关功能不可用"));
            }
        }

        var current = await descriptors.LoadAsync(cancellationToken);
        if (current is not null)
        {
            foreach (var (id, _) in manifest.Conflicts)
            {
                if (current.Plugins.Any(p => p.Id == id))
                {
                    findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "conflict", $"与已启用的插件 {id} 冲突"));
                }
            }
        }

        // 导出的契约程序集必须在包里
        foreach (var export in manifest.Exports)
        {
            if (!libEntries.Any(e => string.Equals(Path.GetFileNameWithoutExtension(e), export, StringComparison.OrdinalIgnoreCase)))
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "exports-missing", $"清单导出的程序集 {export} 不在包里"));
            }
        }

        // 共享程序集的私有副本：不解包，记警告（加载器也会忽略）
        foreach (var entry in libEntries)
        {
            var name = Path.GetFileNameWithoutExtension(entry);
            if (entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && SharedAssemblies.IsShared(name))
            {
                sharedCopies.Add(entry);
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "shared-copy", $"包里带了共享程序集 {name} 的私有副本，已忽略（用 NetPress.Plugin.Sdk 打包不会出现）"));
            }
        }

        // 主程序集引用的 SDK 版本，以及私有依赖的身份（给漏洞库查）
        var privateAssemblies = new List<(string Name, Version Version)>();
        using (var zip = ZipFile.OpenRead(path))
        {
            foreach (var entry in zip.Entries.Where(e => libEntries.Contains(e.FullName, StringComparer.Ordinal) && e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !sharedCopies.Contains(e.FullName)))
            {
                try
                {
                    using var stream = new MemoryStream();
                    using (var source = entry.Open())
                    {
                        await source.CopyToAsync(stream, cancellationToken);
                    }

                    stream.Position = 0;
                    using var pe = new PEReader(stream);
                    var metadata = pe.GetMetadataReader();
                    var definition = metadata.GetAssemblyDefinition();
                    var assemblyName = metadata.GetString(definition.Name);
                    if (string.Equals(entry.Name, manifest.Assembly, StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var handle in metadata.AssemblyReferences)
                        {
                            var reference = metadata.GetAssemblyReference(handle);
                            if (string.Equals(metadata.GetString(reference.Name), HostSdkName, StringComparison.Ordinal) && (reference.Version.Major != HostSdkVersion.Major || reference.Version > HostSdkVersion))
                            {
                                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "sdk-version", $"插件编译时引用的 NetPress.Sdk {reference.Version} 与宿主的 {HostSdkVersion} 不兼容（主版本必须相同且不高于宿主）"));
                            }
                        }
                    }
                    else
                    {
                        privateAssemblies.Add((assemblyName, definition.Version));
                    }
                }
                catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException)
                {
                    findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "layout", $"{entry.FullName} 不是合法的 .NET 程序集：{ex.Message}"));
                }
            }
        }

        // 漏洞库（NuGet 源的 VulnerabilityInfo）：私有依赖按程序集名当包名查
        if (install.Audit && settings.AuditVulnerabilities && privateAssemblies.Count > 0)
        {
            await AuditVulnerabilitiesAsync(privateAssemblies, findings, cancellationToken);
        }
    }

    private async Task AuditVulnerabilitiesAsync(List<(string Name, Version Version)> assemblies, List<PluginAuditFinding> findings, CancellationToken cancellationToken)
    {
        var sources = Sources(null);
        if (sources.Count == 0)
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Info, "audit-unavailable", "没有配置插件源，跳过漏洞库检查"));
            return;
        }

        var checkedAny = false;
        using var cache = new SourceCacheContext();
        foreach (var source in sources)
        {
            try
            {
                var repository = Repository.Factory.GetCoreV3(source.Url);
                var resource = await repository.GetResourceAsync<IVulnerabilityInfoResource>(cancellationToken);
                if (resource is null)
                {
                    continue;
                }

                var info = await resource.GetVulnerabilityInfoAsync(cache, NullLogger.Instance, cancellationToken);
                if (info?.KnownVulnerabilities is not { } known)
                {
                    continue;
                }

                checkedAny = true;
                foreach (var (name, version) in assemblies)
                {
                    var nugetVersion = new NuGetVersion(version.Major, version.Minor, version.Build < 0 ? 0 : version.Build);
                    foreach (var page in known)
                    {
                        if (!page.TryGetValue(name, out var vulnerabilities))
                        {
                            continue;
                        }

                        foreach (var vulnerability in vulnerabilities.Where(v => v.Versions.Satisfies(nugetVersion)))
                        {
                            var severity = vulnerability.Severity is PackageVulnerabilitySeverity.High or PackageVulnerabilitySeverity.Critical ? PluginAuditSeverity.Error : PluginAuditSeverity.Warning;
                            findings.Add(new PluginAuditFinding(severity, "vulnerability", $"私有依赖 {name} {nugetVersion} 有已知漏洞（{vulnerability.Severity}）：{vulnerability.Url}"));
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is NuGetProtocolException or HttpRequestException or IOException or InvalidOperationException)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "audit-unavailable", $"插件源 {source.Name} 的漏洞库不可用：{ex.Message}"));
            }
        }

        if (!checkedAny)
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Info, "audit-unavailable", "配置的插件源都不提供漏洞库，跳过漏洞检查"));
        }
    }

    private List<PluginSourceOptions> Sources(string? name)
    {
        var all = options.Value.Sources.Where(static s => !string.IsNullOrWhiteSpace(s.Url)).ToList();
        return name is null ? all : all.Where(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // 留给临时目录清理
        }
        catch (UnauthorizedAccessException)
        {
            // 同上
        }
    }
}
