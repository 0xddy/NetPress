using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Shells;
using NetPress.Plugins;
using NetPress.Shells;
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
/// <param name="Code">代码：<c>host-version</c>、<c>dependency-missing</c>、<c>dependency-version</c>、<c>conflict</c>、<c>sdk-version</c>、<c>shared-copy</c>、<c>vulnerability</c>、<c>signature</c>、<c>hash</c>、<c>package-mismatch</c>、<c>manifest</c>、<c>layout</c>、<c>too-large</c>、<c>runtime-install-disabled</c>、<c>audit-unavailable</c>；从地址安装还有 <c>url</c>、<c>private-address</c>、<c>download</c>。</param>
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

    /// <summary>更新器先落盘候选版本，保留回滚包；普通安装按插件 ID 覆盖。</summary>
    internal bool KeepPreviousVersions { get; init; }
}

/// <summary>安装结果。</summary>
/// <param name="Succeeded">是否已落盘。</param>
/// <param name="Id">插件 ID；清单没解析出来为 <see langword="null"/>。</param>
/// <param name="Version">版本。</param>
/// <param name="Directory">解包目录。</param>
/// <param name="Sha256">包文件的 SHA-256。</param>
/// <param name="Signature">签名信息；未签名为 <see langword="null"/>。</param>
/// <param name="Findings">审计发现（成功时也可能有警告）。</param>
/// <param name="Replaced">同 ID 的已安装插件包被覆盖了。</param>
public sealed record PluginInstallResult(bool Succeeded, string? Id, SemanticVersion? Version, string? Directory, string? Sha256, PluginSignatureInfo? Signature, IReadOnlyList<PluginAuditFinding> Findings, bool Replaced)
{
    /// <summary>覆盖已启用的插件时切换站点运行时的结果。</summary>
    public ShellChangeResult? Switched { get; init; }

    /// <summary>错误级的发现。</summary>
    public IEnumerable<PluginAuditFinding> Errors => Findings.Where(static f => f.Severity == PluginAuditSeverity.Error);
}

/// <summary>卸载结果。</summary>
/// <param name="Succeeded">是否删除了包。</param>
/// <param name="Message">失败原因；成功为 <see langword="null"/>。</param>
/// <param name="Code">机器可读的失败码：<c>invalid-id</c>、<c>immutable</c>、<c>install-directory</c>、<c>not-installed</c>、<c>enabled</c>、<c>other-versions-installed</c>、<c>not-ready</c>、<c>cleanup-unavailable</c>、<c>cleanup-failed</c>、<c>package-store</c>、<c>package-delete-failed</c>。</param>
public sealed record PluginUninstallResult(bool Succeeded, string? Message, string? Code = null)
{
    /// <summary>卸载成功但伴随的非致命告警（如仅删包模式下卸载回调抛错）。</summary>
    public string? Warning { get; init; }
}

/// <summary>为历史上传或本地安装包显式认领命名源的结果。</summary>
/// <param name="Succeeded">是否成功认领。</param>
/// <param name="Message">失败原因或说明。</param>
/// <param name="Source">认领后的命名源名称。</param>
/// <param name="Code">机器可读结果码：<c>claimed</c>、<c>invalid-id</c>、<c>immutable</c>、<c>install-directory</c>、<c>source-not-found</c>、<c>not-installed</c>、<c>source-unavailable</c>、<c>not-found</c>。</param>
public sealed record PluginClaimSourceResult(bool Succeeded, string? Message, string? Source = null, string? Code = null);

/// <summary>插件源里的一个包。</summary>
/// <param name="Id">包 ID。</param>
/// <param name="Version">最新版本（市场源为当前宿主兼容的最高推荐版本）。</param>
/// <param name="Title">标题。</param>
/// <param name="Description">描述。</param>
/// <param name="Authors">作者。</param>
/// <param name="Source">来自哪个源。</param>
public sealed record PluginPackageInfo(string Id, string Version, string? Title, string? Description, string? Authors, string Source)
{
    /// <summary>包种类（如 <c>plugin</c> / <c>theme</c>）；NuGet 源缺省为 <see langword="null"/>。</summary>
    public string? Kind { get; init; }

    /// <summary>市场分类标识。</summary>
    public string? Category { get; init; }

    /// <summary>搜索标签。</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>图标地址（仅可信静态 PNG 地址）；无则为 <see langword="null"/>。</summary>
    public string? IconUrl { get; init; }

    /// <summary>项目主页（仅合法 http/https）；无则为 <see langword="null"/>。</summary>
    public string? Homepage { get; init; }

    /// <summary>许可证。</summary>
    public string? License { get; init; }

    /// <summary>是否官方认证。</summary>
    public bool Verified { get; init; }

    /// <summary>是否精选推荐。</summary>
    public bool Featured { get; init; }

    /// <summary>该版本对 NetPress 宿主的版本要求（<c>requires.netpress</c>）。</summary>
    public string? RequiresNetPress { get; init; }

    /// <summary>该版本是否兼容当前宿主版本（NuGet 源默认 <see langword="true"/>）。</summary>
    public bool HostCompatible { get; init; } = true;

    /// <summary>该版本包文件的 SHA-256（市场源提供）。</summary>
    public string? Sha256 { get; init; }

    /// <summary>该版本包文件大小（字节，市场源提供）。</summary>
    public long? Size { get; init; }

    /// <summary>该版本的发布时间（市场源提供）。</summary>
    public DateTimeOffset? PublishedAt { get; init; }

    /// <summary>市场单包详情相对路径或标识。</summary>
    public string? DetailUrl { get; init; }

    /// <summary>英文简介（应用市场双语展示用，可选）。</summary>
    public string? DescriptionEn { get; init; }
}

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

    /// <summary>来源：上传为 <c>upload</c>，从地址安装为（去掉用户信息的）地址，否则插件源的名字。</summary>
    public string Source { get; set; } = "upload";

    /// <summary>签名证书主题；未签名为 <see langword="null"/>。</summary>
    public string? Signer { get; set; }

    /// <summary>签名证书指纹；未签名为 <see langword="null"/>。</summary>
    public string? Fingerprint { get; set; }

    /// <summary>包的 NuGet ID（nuspec 的 id）；SDK 打的包等于插件 ID，手工打的可能不同，更新检查按它问源。没有 nuspec 为 <see langword="null"/>。</summary>
    public string? PackageId { get; set; }

    /// <summary>解包目录（不写进文件，读出来时填）。</summary>
    [JsonIgnore]
    public string Directory { get; set; } = "";
}

/// <summary><c>install.json</c> 的序列化上下文。</summary>
[JsonSerializable(typeof(InstalledPackageInfo))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
internal sealed partial class InstalledPackageJsonContext : JsonSerializerContext;

/// <summary>
/// 插件包安装器：上传、从插件源或从地址取 nupkg → 哈希与签名 → 清单 → 审计（宿主版本、依赖、冲突、SDK 版本、共享程序集副本、漏洞库）→
/// 解包到 <c>{Plugins:InstallDirectory}/{id}/{version}/</c>（主程序集与私有依赖平铺在根，<c>wwwroot</c> 等原样）→ 刷新插件目录。
/// 普通安装覆盖同 ID 的包。已启用插件成功切换到新包后再清理旧包；新装或已停用的插件可另行启用。
/// 落盘、取包、签名、程序集审计与解包走共用的 <see cref="PackagePipeline"/>；多实例同步（<see cref="IPackageSynchronizer.SyncAsync"/>）只认合法插件 ID 的行（主题包共用 <c>plugin_packages</c>）。
/// </summary>
public interface IPluginInstaller : IPackageSynchronizer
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

    /// <summary>
    /// 从地址安装：下载地址指向的 .nupkg 静态文件（<see cref="PackagePipeline.DownloadAsync"/>：只认 http / https，缺省不连本机与内网地址，
    /// 期望哈希取 <see cref="PluginInstallOptions.ExpectedSha256"/>），再同上传的包一样审计、解包。来源记成地址（没有源可以查更新）。
    /// 先做前置检查：不可变部署或没有安装目录时不下载。
    /// </summary>
    /// <param name="url">包文件的地址。</param>
    /// <param name="options">选项（<see cref="PluginInstallOptions.Source"/> 不用）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果；下载失败的码见 <see cref="PackagePipeline.DownloadAsync"/>。</returns>
    Task<PluginInstallResult> InstallFromUrlAsync(Uri url, PluginInstallOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>在配置的插件源里搜索。</summary>
    /// <param name="query">关键词。</param>
    /// <param name="take">最多几条。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包列表。</returns>
    Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take = 20, CancellationToken cancellationToken = default);

    /// <summary>按可选源名与分类搜索或浏览插件源（先按源过滤再请求，市场源支持空关键词默认浏览）。</summary>
    /// <param name="query">关键词（市场源可为空串）。</param>
    /// <param name="take">最多几条。</param>
    /// <param name="source">只查询指定源；空为全部生效源。</param>
    /// <param name="category">只保留指定分类。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包列表。</returns>
    Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take, string? source, string? category = null, CancellationToken cancellationToken = default) =>
        SearchAsync(query, take, cancellationToken);

    /// <summary>是否存在支持无关键词目录浏览的生效插件源（静态应用市场源）。</summary>
    /// <param name="source">只检查指定源；空为全部生效源。</param>
    /// <returns>存在可浏览源时为 <see langword="true"/>。</returns>
    bool HasBrowseableSources(string? source = null) => false;

    /// <summary>获取市场源声明的分类清单（按分类 ID 去重保序）。</summary>
    /// <param name="source">只查询指定源；空为全部生效市场源。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>分类列表。</returns>
    Task<IReadOnlyList<MarketplaceCategoryInfo>> GetCategoriesAsync(string? source = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MarketplaceCategoryInfo>>([]);

    /// <summary>获取单个插件在指定市场源中的完整详情。</summary>
    /// <param name="source">已注册的市场源名称。</param>
    /// <param name="packageId">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>市场详情；源不是市场源或找不到包返回 <see langword="null"/>。</returns>
    Task<MarketplacePluginDetail?> GetMarketplaceDetailAsync(string source, string packageId, CancellationToken cancellationToken = default) =>
        Task.FromResult<MarketplacePluginDetail?>(null);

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

    /// <summary>列出插件源上某个包的全部版本，并报告本次请求失败的源名。</summary>
    /// <param name="packageId">包 ID。</param>
    /// <param name="source">只查询指定源；空为全部生效源。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>版本列表与失败源名列表。</returns>
    async Task<PackageVersionsResult> VersionsWithStatusAsync(string packageId, string? source = null, CancellationToken cancellationToken = default) =>
        new(await VersionsAsync(packageId, cancellationToken), []);

    /// <summary>已安装的包（读各目录的 <c>install.json</c>）。</summary>
    /// <returns>列表。</returns>
    IReadOnlyList<InstalledPackageInfo> Installed();

    /// <summary>将历史上传或无源安装的插件包显式认领到已配置的命名源（校验源上存在该包后改写来源记录，不改变运行状态）。</summary>
    /// <param name="pluginId">插件 ID。</param>
    /// <param name="sourceName">目标命名源名称。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>认领结果。</returns>
    Task<PluginClaimSourceResult> ClaimSourceAsync(string pluginId, string sourceName, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PluginClaimSourceResult(false, "当前安装器不支持认领插件源", Code: "unsupported"));
}

/// <inheritdoc cref="IPluginInstaller"/>
public sealed class PluginInstaller : IPluginInstaller, ILockedPackageSynchronizer
{
    private const string ManifestEntry = "plugin.json";
    internal const string LockPrefix = "plugin-package:";

    private readonly IOptions<PluginOptions> _options;
    private readonly IPluginCatalog _catalog;
    private readonly IShellDescriptorStore _descriptors;
    private readonly TimeProvider _time;
    private readonly ILogger<PluginInstaller> _logger;
    private readonly PluginLoader _loader;
    private readonly ShellHost _shells;
    private readonly IEnumerable<IPluginDataEraser> _erasers;
    private readonly PackagePipeline _pipeline;
    private readonly SiteMutationLock _mutationLock;
    private readonly IPluginPackageStore? _packages;

    /// <summary>创建插件安装器（兼容旧构造签名，使用进程内共享锁协调表包装传入的分布式锁）。</summary>
    public PluginInstaller(
        IOptions<PluginOptions> options,
        IPluginCatalog catalog,
        IShellDescriptorStore descriptors,
        TimeProvider time,
        ILogger<PluginInstaller> logger,
        PluginLoader loader,
        ShellHost shells,
        IEnumerable<IPluginDataEraser> erasers,
        PackagePipeline pipeline,
        IDistributedLock packageLock,
        IPluginPackageStore? packages = null)
        : this(options, catalog, descriptors, time, logger, loader, shells, erasers, pipeline, SiteMutationLock.For(packageLock), packages)
    {
    }

    /// <summary>创建插件安装器并使用宿主的单站点写锁协调跨实例包同步与启用变更。</summary>
    [ActivatorUtilitiesConstructor]
    public PluginInstaller(
        IOptions<PluginOptions> options,
        IPluginCatalog catalog,
        IShellDescriptorStore descriptors,
        TimeProvider time,
        ILogger<PluginInstaller> logger,
        PluginLoader loader,
        ShellHost shells,
        IEnumerable<IPluginDataEraser> erasers,
        PackagePipeline pipeline,
        SiteMutationLock mutationLock,
        IPluginPackageStore? packages = null,
        IDistributedLock? packageLock = null)
    {
        _ = packageLock;
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(descriptors);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(shells);
        ArgumentNullException.ThrowIfNull(erasers);
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(mutationLock);
        _options = options;
        _catalog = catalog;
        _descriptors = descriptors;
        _time = time;
        _logger = logger;
        _loader = loader;
        _shells = shells;
        _erasers = erasers;
        _pipeline = pipeline;
        _mutationLock = mutationLock;
        _packages = packages;
    }
    /// <inheritdoc />
    public async Task<PluginInstallResult> InstallAsync(Stream package, PluginInstallOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        options ??= new PluginInstallOptions();
        return await InstallCoreAsync(package, PackagePipeline.UploadSource, options, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PluginInstallResult> InstallAsync(string packageId, string? version = null, PluginInstallOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        options ??= new PluginInstallOptions();
        // 没配源时照旧报 source；配了源先做前置检查，免得白下载
        if (_pipeline.Sources(options.Source).Count > 0 && Precheck(fromStore: false) is { } refused)
        {
            return refused;
        }

        using var spooled = await _pipeline.FetchAsync(packageId, version, options.Source, options.ExpectedSha256, cancellationToken);
        return await InstallSpooledAsync(spooled, options, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PluginInstallResult> InstallFromUrlAsync(Uri url, PluginInstallOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        options ??= new PluginInstallOptions();
        if (Precheck(fromStore: false) is { } refused)
        {
            return refused;
        }

        using var spooled = await _pipeline.DownloadAsync(url, options.ExpectedSha256, cancellationToken);
        return await InstallSpooledAsync(spooled, options, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take = 20, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return _pipeline.SearchAsync(query, take, cancellationToken: cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take, string? source, string? category = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return _pipeline.SearchAsync(query, take, packageType: null, tag: null, sourceName: source, category: category, cancellationToken: cancellationToken);
    }

    /// <inheritdoc />
    public bool HasBrowseableSources(string? source = null) => _pipeline.HasBrowseableSources(source);

    /// <inheritdoc />
    public Task<IReadOnlyList<MarketplaceCategoryInfo>> GetCategoriesAsync(string? source = null, CancellationToken cancellationToken = default) =>
        _pipeline.GetCategoriesAsync(source, cancellationToken);

    /// <inheritdoc />
    public Task<MarketplacePluginDetail?> GetMarketplaceDetailAsync(string source, string packageId, CancellationToken cancellationToken = default) =>
        _pipeline.GetMarketplaceDetailAsync(source, packageId, cancellationToken);

    /// <inheritdoc />
    public Task<PluginUninstallResult> UninstallAsync(string pluginId, SemanticVersion? version = null, CancellationToken cancellationToken = default)
        => UninstallAsync(pluginId, version, deleteData: false, cancellationToken);

    /// <inheritdoc />
    public async Task<PluginUninstallResult> UninstallAsync(string pluginId, SemanticVersion? version, bool deleteData, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        if (!PluginId.IsValid(pluginId))
        {
            return new PluginUninstallResult(false, $"插件 ID「{pluginId}」不合法", "invalid-id");
        }

        if (!_options.Value.AllowRuntimeInstall)
        {
            return new PluginUninstallResult(false, "不可变部署模式（Plugins:AllowRuntimeInstall=false）：不能删除预置的插件包", "immutable");
        }

        if (_options.Value.InstallDirectory is not { Length: > 0 } root)
        {
            return new PluginUninstallResult(false, "没有配置安装目录（Plugins:InstallDirectory）", "install-directory");
        }

        return await _mutationLock.ExecuteAsync(
            "plugin-uninstall",
            async (lease, ct) =>
            {
                var fullRoot = Path.GetFullPath(root);
                var rootWithSeparator = Path.TrimEndingDirectorySeparator(fullRoot) + Path.DirectorySeparatorChar;
                var pluginDirectory = Path.GetFullPath(Path.Combine(fullRoot, pluginId));
                var target = version is null ? pluginDirectory : Path.GetFullPath(Path.Combine(pluginDirectory, version.ToNormalizedString()));
                var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!target.StartsWith(rootWithSeparator, pathComparison))
                {
                    return new PluginUninstallResult(false, $"非法的卸载目录：{pluginId}", "invalid-id");
                }

                var hasLocal = Directory.Exists(target);
                if (hasLocal && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                {
                    return new PluginUninstallResult(false, $"拒绝删除符号链接目录：{target}", "invalid-id");
                }

                var normalizedVersion = version?.ToNormalizedString();
                IReadOnlyList<StoredPackageInfo> stored = [];
                if (_packages is not null)
                {
                    try
                    {
                        stored = [.. (await _packages.ListAsync(ct)).Where(p => p.Id == pluginId)];
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        PluginLog.PackageStoreFailed(_logger, pluginId, ex.Message);
                        return new PluginUninstallResult(false, $"无法读取共享插件包存储：{ex.Message}", "package-store");
                    }
                }

                var hasStored = normalizedVersion is null
                    ? stored.Count > 0
                    : stored.Any(p => string.Equals(p.Version, normalizedVersion, StringComparison.OrdinalIgnoreCase));
                if (!hasLocal && !hasStored)
                {
                    return new PluginUninstallResult(false, version is null ? $"没有安装 {pluginId}" : $"没有安装 {pluginId} {version}", "not-installed");
                }

                await _catalog.RefreshAsync(ct);

                // 同时检查持久化描述与本机当前运行时描述，防止存储为空或落后窗口下误删仍在运行的插件。
                var current = await _descriptors.LoadAsync(ct);
                var live = _shells.IsReady ? _shells.Current.Descriptor : null;
                foreach (var enabled in (current?.Plugins ?? []).Concat(live?.Plugins ?? []))
                {
                    if (enabled.Id == pluginId && (deleteData || version is null || enabled.Version == version))
                    {
                        return new PluginUninstallResult(
                            false,
                            deleteData
                                ? $"插件 {pluginId} {enabled.Version} 已启用，先停用再删除数据"
                                : $"插件 {pluginId} {enabled.Version} 已启用，先停用再卸载",
                            "enabled");
                    }
                }

                var hasOtherInstalledVersions = false;
                if (version is not null)
                {
                    if (Directory.Exists(pluginDirectory))
                    {
                        hasOtherInstalledVersions = Directory.EnumerateDirectories(pluginDirectory)
                            .Any(dir => !string.Equals(Path.GetFullPath(dir), target, pathComparison));
                    }

                    if (!hasOtherInstalledVersions)
                    {
                        hasOtherInstalledVersions = stored.Any(p => !string.Equals(p.Version, normalizedVersion, StringComparison.OrdinalIgnoreCase));
                    }
                }

                var hasNonInstalledOrigin = _catalog.Find(pluginId).Any(static d => d.Origin != PluginOrigin.Installed);
                var hasOtherRemaining = hasOtherInstalledVersions || hasNonInstalledOrigin;

                if (hasOtherRemaining && deleteData)
                {
                    return new PluginUninstallResult(
                        false,
                        hasNonInstalledOrigin
                            ? $"插件 {pluginId} 仍存在随附、内置或开发来源副本，删除覆盖包时不能删除插件数据"
                            : $"插件 {pluginId} 仍安装有其他版本，仅清理单个版本时不能删除插件数据",
                        "other-versions-installed");
                }

                string? warning = null;
                if (deleteData)
                {
                    var descriptor = _catalog.Find(pluginId)
                        .FirstOrDefault(d => d.Origin == PluginOrigin.Installed && (version is null || d.Version == version));
                    if (descriptor is null)
                    {
                        return new PluginUninstallResult(
                            false,
                            $"插件 {pluginId} 缺少可执行的本地清单或程序集，无法执行数据清理；请先同步修复插件包，或改用不删除数据的方式仅移除插件包",
                            "cleanup-unavailable");
                    }

                    var shell = TryEnterShell(_shells);
                    if (shell is null)
                    {
                        return new PluginUninstallResult(
                            false,
                            $"站点运行时尚未就绪，无法执行插件 {pluginId} 的数据清理；请待站点就绪后重试，或改用不删除数据的方式仅移除插件包",
                            "not-ready");
                    }

                    try
                    {
                        if (!TryResolveUninstallDependencies(descriptor, shell, strict: true, out var dependencies, out var missingReason))
                        {
                            return new PluginUninstallResult(false, missingReason, "cleanup-unavailable");
                        }

                        LoadedPlugin? loaded = null;
                        try
                        {
                            loaded = _loader.Acquire(descriptor, dependencies);
                            var instance = loaded.CreateInstance();
                            await using var scope = shell.CreateScope();
                            var context = new PluginLifecycleContext
                            {
                                Plugin = new PluginContext(descriptor.Id, descriptor.Version, descriptor.Directory, IsBuiltIn: false),
                                Services = scope.ServiceProvider,
                                DeleteData = true,
                                CancellationToken = ct,
                            };
                            await instance.OnUninstallingAsync(context, deleteData: true);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            PluginLog.UninstallCleanupFailed(_logger, pluginId, ex);
                            return new PluginUninstallResult(
                                false,
                                $"插件 {pluginId} 的卸载清理失败（数据可能已部分删除），已保留插件包以便排查重试，或改用不删除数据的方式仅移除插件包：{ex.Message}",
                                "cleanup-failed");
                        }
                        finally
                        {
                            if (loaded is not null)
                            {
                                _loader.Release(loaded);
                            }
                        }
                    }
                    finally
                    {
                        shell.Exit();
                    }

                    foreach (var eraser in _erasers)
                    {
                        try
                        {
                            await eraser.EraseAsync(pluginId, ct);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            PluginLog.UninstallEraseFailed(_logger, pluginId, ex);
                            return new PluginUninstallResult(
                                false,
                                $"清理插件 {pluginId} 的宿主数据失败（数据可能已部分删除），已保留插件包以便排查重试，或改用不删除数据的方式仅移除插件包：{ex.Message}",
                                "cleanup-failed");
                        }
                    }

                    if (_packages is not null && hasStored)
                    {
                        try
                        {
                            await _packages.RemoveAsync(pluginId, normalizedVersion, CancellationToken.None);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            PluginLog.PackageStoreFailed(_logger, pluginId, ex.Message);
                            return new PluginUninstallResult(
                                false,
                                $"插件 {pluginId} 的数据已清理，但从共享插件包存储移除失败（状态待确认）；请改用不删除数据的方式重试仅删包：{ex.Message}",
                                "package-store");
                        }
                    }

                    if (hasLocal)
                    {
                        try
                        {
                            DeleteLocalPackageDirectory(target, pluginDirectory, version is not null);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            PluginLog.UninstallDirectoryDeleteFailed(_logger, pluginId, target, ex.Message);
                            return new PluginUninstallResult(
                                false,
                                $"插件 {pluginId} 的数据已清理，但本地插件目录移除失败（可能仍有文件残留）；请解除占用后改用不删除数据的方式重试仅删包：{ex.Message}",
                                "package-delete-failed");
                        }
                    }
                }
                else
                {
                    // 多实例共享存储先删，避免本地删完但共享存储失败导致重启或新节点重新拉回旧包。
                    if (_packages is not null && hasStored)
                    {
                        try
                        {
                            await _packages.RemoveAsync(pluginId, normalizedVersion, ct);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            PluginLog.PackageStoreFailed(_logger, pluginId, ex.Message);
                            return new PluginUninstallResult(false, $"无法从共享插件包存储移除 {pluginId}：{ex.Message}", "package-store");
                        }
                    }

                    // 卸载回调：仅在移除该插件的最后一个（且无随附/开发/内置副本）版本时运行；删覆盖包或历史版本只删包，不动插件数据。
                    if (!hasOtherRemaining)
                    {
                        var descriptor = _catalog.Find(pluginId)
                            .FirstOrDefault(d => d.Origin == PluginOrigin.Installed && (version is null || d.Version == version));
                        if (descriptor is not null && TryEnterShell(_shells) is { } shell)
                        {
                            try
                            {
                                TryResolveUninstallDependencies(descriptor, shell, strict: false, out var dependencies, out _);
                                LoadedPlugin? loaded = null;
                                try
                                {
                                    loaded = _loader.Acquire(descriptor, dependencies);
                                    var instance = loaded.CreateInstance();
                                    await using var scope = shell.CreateScope();
                                    var context = new PluginLifecycleContext
                                    {
                                        Plugin = new PluginContext(descriptor.Id, descriptor.Version, descriptor.Directory, IsBuiltIn: false),
                                        Services = scope.ServiceProvider,
                                        DeleteData = false,
                                        CancellationToken = ct,
                                    };
                                    await instance.OnUninstallingAsync(context, deleteData: false);
                                }
                                catch (Exception ex) when (ex is not OperationCanceledException)
                                {
                                    PluginLog.UninstallCallbackFailed(_logger, pluginId, ex);
                                    warning = $"插件 {pluginId} 的卸载回调执行失败，已按仅删包模式移除插件包：{ex.Message}";
                                }
                                finally
                                {
                                    if (loaded is not null)
                                    {
                                        _loader.Release(loaded);
                                    }
                                }
                            }
                            finally
                            {
                                shell.Exit();
                            }
                        }
                    }

                    if (hasLocal)
                    {
                        try
                        {
                            DeleteLocalPackageDirectory(target, pluginDirectory, version is not null);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            PluginLog.UninstallDirectoryDeleteFailed(_logger, pluginId, target, ex.Message);
                            return new PluginUninstallResult(false, $"无法删除插件目录 {target}：{ex.Message}", "package-delete-failed");
                        }
                    }
                }

                await _catalog.RefreshAsync(CancellationToken.None);
                var removed = version?.ToNormalizedString() ?? "*";
                PluginLog.PluginUninstalled(_logger, pluginId, removed);
                return new PluginUninstallResult(true, null) { Warning = warning };
            },
            cancellationToken);
    }

    private static ShellContext? TryEnterShell(ShellHost shells)
    {
        if (!shells.IsReady)
        {
            return null;
        }

        try
        {
            return shells.Enter();
        }
        catch (ShellNotReadyException)
        {
            return null;
        }
    }

    private static bool TryResolveUninstallDependencies(
        PluginDescriptor descriptor,
        ShellContext shell,
        bool strict,
        out LoadedPlugin[] dependencies,
        out string? missingReason)
    {
        if (descriptor.Manifest.Dependencies.Count == 0 && descriptor.Manifest.OptionalDependencies.Count == 0)
        {
            dependencies = [];
            missingReason = null;
            return true;
        }

        var loadedById = shell.Plugins.ToDictionary(static plugin => plugin.Context.Id, StringComparer.Ordinal);
        var resolved = new List<LoadedPlugin>();

        foreach (var (dependencyId, constraint) in descriptor.Manifest.Dependencies)
        {
            if (!loadedById.TryGetValue(dependencyId, out var loaded)
                || !VersionConstraint.TryParse(constraint, out var range)
                || range is null
                || !VersionConstraint.Satisfies(range, loaded.Context.Version))
            {
                if (strict)
                {
                    dependencies = [];
                    missingReason = $"插件 {descriptor.Id} 的数据清理需要已启用的依赖 {dependencyId}（{constraint}）";
                    return false;
                }

                continue;
            }

            resolved.Add(loaded.Loaded);
        }

        foreach (var (dependencyId, constraint) in descriptor.Manifest.OptionalDependencies)
        {
            if (loadedById.TryGetValue(dependencyId, out var loaded)
                && VersionConstraint.TryParse(constraint, out var range)
                && range is not null
                && VersionConstraint.Satisfies(range, loaded.Context.Version))
            {
                resolved.Add(loaded.Loaded);
            }
        }

        dependencies = [.. resolved];
        missingReason = null;
        return true;
    }

    private static void DeleteLocalPackageDirectory(string target, string pluginDirectory, bool singleVersion)
    {
        Directory.Delete(target, recursive: true);
        if (singleVersion && Directory.Exists(pluginDirectory) && !Directory.EnumerateFileSystemEntries(pluginDirectory).Any())
        {
            Directory.Delete(pluginDirectory);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PluginPackageInfo>> VersionsAsync(string packageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        return _pipeline.VersionsAsync(packageId, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PackageVersionsResult> VersionsWithStatusAsync(string packageId, string? source = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        return _pipeline.VersionsWithStatusAsync(packageId, source, cancellationToken);
    }

    /// <summary>多实例：拉取共享存储里有、本地缺失或摘要不同的插件包，并清理经共享代次确认已移除的本地覆盖包；主题包的行（ID 不是合法插件 ID）跳过。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>这次同步或清理的包（拉取为 <c>id@version</c>，确认移除为 <c>-id@version</c>）。</returns>
    public async Task<IReadOnlyList<string>> SyncAsync(CancellationToken cancellationToken = default) =>
        (await SyncWithStatusAsync(cancellationToken)).Changed;

    /// <inheritdoc />
    public Task<PackageSyncResult> SyncWithStatusAsync(CancellationToken cancellationToken = default) =>
        _mutationLock.ExecuteAsync("plugin-sync", (lease, ct) => SyncLockedAsync(lease, packageIds: null, ct), cancellationToken);

    /// <inheritdoc />
    public async Task<PackageSyncResult> SyncLockedAsync(SiteMutationLease lease, IReadOnlyCollection<string>? packageIds = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lease.ThrowIfInvalid(_mutationLock);

        var settings = _options.Value;
        if (_packages is null || !settings.SyncPackages || !settings.AllowRuntimeInstall || settings.InstallDirectory is not { Length: > 0 } root)
        {
            return PackageSyncResult.Empty;
        }

        var targets = packageIds?.Where(PluginId.IsValid).ToHashSet(StringComparer.Ordinal);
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
            PluginLog.PackageStoreFailed(_logger, "*", ex.Message);
            return new PackageSyncResult([], [], [], ex.Message);
        }

        var synced = new List<string>();
        var removedIds = new HashSet<string>(StringComparer.Ordinal);
        var failedIds = new HashSet<string>(StringComparer.Ordinal);
        var keep = new HashSet<(string Id, string Version)>();
        foreach (var info in stored)
        {
            // 主题包与插件包共用一张表：主题 ID 不带点，插件 ID 至少两段，按 ID 形状分开
            if (!PluginId.IsValid(info.Id) || !SemanticVersion.TryParse(info.Version, out var parsedVersion))
            {
                continue;
            }

            if (targets is not null && !targets.Contains(info.Id))
            {
                continue;
            }

            var normalized = parsedVersion.ToNormalizedString();
            keep.Add((info.Id, normalized));
            try
            {
                var directory = Path.Combine(root, info.Id, normalized);
                var local = _pipeline.ReadMetadata(directory);
                if (local is not null && string.Equals(local.Sha256, info.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    // 本地已是最新摘要：刷新共享代次标记，防止离线删除再同字节重装后被旧代次误清。
                    await MarkStoredAsync(directory, local, cancellationToken);
                    continue;
                }

                await using var content = await _packages.OpenAsync(info.Id, info.Version, cancellationToken);
                if (content is null)
                {
                    failedIds.Add(info.Id);
                    continue;
                }

                var result = await InstallCoreAsync(content, info.Source, new PluginInstallOptions { ExpectedSha256 = info.Sha256, Force = true, Audit = false }, cancellationToken, fromStore: true);
                if (result.Succeeded)
                {
                    var installedMeta = _pipeline.ReadMetadata(directory);
                    if (installedMeta is not null)
                    {
                        await MarkStoredAsync(directory, installedMeta, cancellationToken);
                    }

                    synced.Add($"{info.Id}@{normalized}");
                }
                else
                {
                    failedIds.Add(info.Id);
                    PluginLog.PackageSyncFailed(_logger, info.Id, info.Version, result.Findings.Count > 0 ? result.Findings[^1].Message : "未知原因");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failedIds.Add(info.Id);
                PluginLog.PackageSyncFailed(_logger, info.Id, info.Version, ex.Message);
            }
        }

        // 清理经当前共享库代次历史明确确认已移除的覆盖包（换库或恢复旧快照不会误删未确认的本地包）。
        if (_packages is IPluginPackageSyncHistory)
        {
            await _catalog.RefreshAsync(cancellationToken);
            foreach (var local in Installed())
            {
                if (!PluginId.IsValid(local.Id) || keep.Contains((local.Id, local.Version)))
                {
                    continue;
                }

                if (targets is not null && !targets.Contains(local.Id))
                {
                    continue;
                }

                try
                {
                    if (!Directory.Exists(local.Directory))
                    {
                        continue;
                    }

                    var removal = await CheckRemovalStatusAsync(local, cancellationToken);
                    if (removal == RemovalCheckResult.QueryFailed)
                    {
                        failedIds.Add(local.Id);
                        continue;
                    }

                    if (removal != RemovalCheckResult.ConfirmedRemoved)
                    {
                        continue;
                    }

                    var activeAtVersion = _shells.IsReady
                        && _shells.Current.Descriptor.Plugins.Any(p => p.Id == local.Id && string.Equals(p.Version.ToNormalizedString(), local.Version, StringComparison.OrdinalIgnoreCase));
                    var hasBundledFallback = _catalog.Find(local.Id).Any(static d => d.Origin == PluginOrigin.Bundled);
                    if (activeAtVersion && !hasBundledFallback)
                    {
                        continue;
                    }

                    var hidden = HideAndDeleteVersionDirectory(local.Directory, Path.Combine(root, local.Id));
                    if (hidden)
                    {
                        synced.Add($"-{local.Id}@{local.Version}");
                    }
                    else if (keep.Any(k => k.Id == local.Id))
                    {
                        failedIds.Add(local.Id);
                    }

                    if (!keep.Any(k => k.Id == local.Id))
                    {
                        removedIds.Add(local.Id);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failedIds.Add(local.Id);
                    PluginLog.PackageSyncFailed(_logger, local.Id, local.Version, ex.Message);
                }
            }
        }

        if (synced.Count > 0 || removedIds.Count > 0)
        {
            await _catalog.RefreshAsync(CancellationToken.None);
        }

        if (synced.Count > 0)
        {
            PluginLog.PackagesSynced(_logger, synced.Count);
        }

        return new PackageSyncResult(synced, [.. removedIds], [.. failedIds]);
    }

    /// <inheritdoc />
    public IReadOnlyList<InstalledPackageInfo> Installed() => _pipeline.ReadInstalled(_options.Value.InstallDirectory);

    /// <inheritdoc />
    public async Task<PluginClaimSourceResult> ClaimSourceAsync(string pluginId, string sourceName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        if (!PluginId.IsValid(pluginId))
        {
            return new PluginClaimSourceResult(false, $"插件 ID「{pluginId}」不合法", Code: "invalid-id");
        }

        var settings = _options.Value;
        if (!settings.AllowRuntimeInstall)
        {
            return new PluginClaimSourceResult(false, "不可变部署模式（Plugins:AllowRuntimeInstall=false）：不能修改已安装插件的来源记录", Code: "immutable");
        }

        if (settings.InstallDirectory is not { Length: > 0 })
        {
            return new PluginClaimSourceResult(false, "没有配置安装目录（Plugins:InstallDirectory）", Code: "install-directory");
        }

        var matchingSources = _pipeline.Sources(sourceName.Trim());
        if (matchingSources.Count == 0)
        {
            return new PluginClaimSourceResult(false, $"没有名为 {sourceName.Trim()} 的生效插件源", Code: "source-not-found");
        }

        var source = matchingSources[0];
        var initialInstalled = Installed().Where(p => p.Id == pluginId).ToList();
        if (initialInstalled.Count == 0)
        {
            return new PluginClaimSourceResult(false, $"没有找到已安装的插件 {pluginId}", Code: "not-installed");
        }

        var initialActiveVersion = _shells.IsReady
            ? _shells.Current.Descriptor.Plugins.FirstOrDefault(p => p.Id == pluginId).Version?.ToNormalizedString()
            : null;
        var initialPrimary = initialInstalled.FirstOrDefault(p => initialActiveVersion is not null && string.Equals(p.Version, initialActiveVersion, StringComparison.OrdinalIgnoreCase))
            ?? initialInstalled[0];
        var packageId = string.IsNullOrWhiteSpace(initialPrimary.PackageId) ? pluginId : initialPrimary.PackageId;

        // 网络探针放在站点写锁之外，避免外部源慢响应阻塞全站变更。
        var probe = await _pipeline.VersionsWithStatusAsync(packageId, source.Name, cancellationToken);
        if (probe.FailedSources.Contains(source.Name, StringComparer.OrdinalIgnoreCase))
        {
            return new PluginClaimSourceResult(false, $"插件源 {source.Name} 暂不可用，无法验证并认领 {pluginId}", source.Name, "source-unavailable");
        }

        if (probe.Versions.Count == 0)
        {
            return new PluginClaimSourceResult(false, $"插件源 {source.Name} 上没有 {packageId}，无法认领", source.Name, "not-found");
        }

        return await _mutationLock.ExecuteAsync(
            "plugin-claim-source",
            async (_, ct) =>
            {
                var installed = Installed().Where(p => p.Id == pluginId).ToList();
                if (installed.Count == 0)
                {
                    return new PluginClaimSourceResult(false, $"没有找到已安装的插件 {pluginId}", Code: "not-installed");
                }

                foreach (var record in installed)
                {
                    record.Source = source.Name;
                    await WriteMetadataOnlyAsync(record.Directory, record, ct);
                    if (_packages is not null && settings.SyncPackages)
                    {
                        try
                        {
                            await _packages.UpdateSourceAsync(record.Id, record.Version, source.Name, ct);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            PluginLog.PackageStoreFailed(_logger, record.Id, ex.Message);
                        }
                    }
                }

                return new PluginClaimSourceResult(true, null, source.Name, "claimed");
            },
            cancellationToken);
    }

    /// <summary>检查指定插件是否存在本地或共享存储中的已安装覆盖包（调用方须已持有宿主站点写锁）。</summary>
    internal Task<bool> HasOverridePackagesLockedAsync(string pluginId, CancellationToken cancellationToken) =>
        HasOverridePackagesCoreAsync(pluginId, cancellationToken);

    internal Task<bool> HasOverridePackagesLockedAsync(SiteMutationLease lease, string pluginId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lease.ThrowIfInvalid(_mutationLock);
        return HasOverridePackagesCoreAsync(pluginId, cancellationToken);
    }

    private async Task<bool> HasOverridePackagesCoreAsync(string pluginId, CancellationToken cancellationToken)
    {
        if (_catalog.Find(pluginId).Any(static d => d.Origin == PluginOrigin.Installed))
        {
            return true;
        }

        if (_packages is not null && _options.Value.SyncPackages)
        {
            try
            {
                return (await _packages.ListAsync(cancellationToken)).Any(p => p.Id == pluginId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PluginLog.PackageStoreFailed(_logger, pluginId, ex.Message);
            }
        }

        return false;
    }

    /// <summary>移除某个插件的全部已安装覆盖包（先删共享库并标记代次已移除，再移走本地目录；不执行整插件卸载回调，不删插件数据）。调用方须已持有宿主站点写锁。</summary>
    internal Task<PluginUninstallResult> RemoveOverridePackagesLockedAsync(string pluginId, CancellationToken cancellationToken) =>
        RemoveOverridePackagesCoreAsync(pluginId, cancellationToken);

    internal Task<PluginUninstallResult> RemoveOverridePackagesLockedAsync(SiteMutationLease lease, string pluginId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lease.ThrowIfInvalid(_mutationLock);
        return RemoveOverridePackagesCoreAsync(pluginId, cancellationToken);
    }

    private async Task<PluginUninstallResult> RemoveOverridePackagesCoreAsync(string pluginId, CancellationToken cancellationToken)
    {
        var settings = _options.Value;
        if (settings.InstallDirectory is not { Length: > 0 } root)
        {
            return new PluginUninstallResult(false, "没有配置安装目录（Plugins:InstallDirectory）", "install-directory");
        }

        var fullRoot = Path.GetFullPath(root);
        var rootWithSeparator = Path.TrimEndingDirectorySeparator(fullRoot) + Path.DirectorySeparatorChar;
        var pluginDirectory = Path.GetFullPath(Path.Combine(fullRoot, pluginId));
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!pluginDirectory.StartsWith(rootWithSeparator, pathComparison))
        {
            return new PluginUninstallResult(false, $"非法的安装目录：{pluginId}", "invalid-id");
        }

        if (_packages is not null && settings.SyncPackages)
        {
            try
            {
                await _packages.RemoveAsync(pluginId, version: null, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PluginLog.PackageStoreFailed(_logger, pluginId, ex.Message);
                return new PluginUninstallResult(false, $"无法从共享插件包存储移除 {pluginId}：{ex.Message}", "package-store");
            }
        }

        if (Directory.Exists(pluginDirectory))
        {
            foreach (var versionDir in Directory.EnumerateDirectories(pluginDirectory).ToList())
            {
                if (Path.GetFileName(versionDir).StartsWith('.'))
                {
                    continue;
                }

                HideAndDeleteVersionDirectory(versionDir, pluginDirectory);
            }

            if (Directory.Exists(pluginDirectory) && !Directory.EnumerateFileSystemEntries(pluginDirectory).Any())
            {
                _pipeline.TryDeleteDirectory(pluginDirectory);
            }
        }

        await _catalog.RefreshAsync(CancellationToken.None);
        return new PluginUninstallResult(true, null);
    }

    /// <summary>把指定版本目录先改名成点开头的旧目录（立刻从目录扫描隐藏）再尽力删除。</summary>
    private bool HideAndDeleteVersionDirectory(string versionDirectory, string pluginDirectory)
    {
        if (!Directory.Exists(versionDirectory))
        {
            return false;
        }

        var name = Path.GetFileName(versionDirectory);
        var retired = Path.Combine(pluginDirectory, $".{name}.old-{Guid.NewGuid():N}");
        try
        {
            Directory.Move(versionDirectory, retired);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PluginLog.PackageSyncFailed(_logger, Path.GetFileName(pluginDirectory), name, ex.Message);
            return false;
        }

        _pipeline.TryDeleteDirectory(retired);
        if (Directory.Exists(pluginDirectory) && !Directory.EnumerateFileSystemEntries(pluginDirectory).Any())
        {
            _pipeline.TryDeleteDirectory(pluginDirectory);
        }

        return true;
    }

    private async Task MarkStoredAsync(string versionDirectory, InstalledPackageInfo info, CancellationToken cancellationToken)
    {
        if (_packages is not IPluginPackageSyncHistory history || !Directory.Exists(versionDirectory))
        {
            return;
        }

        var path = Path.Combine(versionDirectory, PackagePipeline.SyncedMarkerFileName);
        try
        {
            if (await history.ObservePluginAsync(info.Id, info.Version, info.Sha256, cancellationToken) is { } generation)
            {
                var marker = $"{generation:N} {info.Sha256}";
                if (!File.Exists(path) || await File.ReadAllTextAsync(path, cancellationToken) != marker)
                {
                    await File.WriteAllTextAsync(path, marker, cancellationToken);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PluginLog.PackageStoreFailed(_logger, info.Id, ex.Message);
        }
    }

    private enum RemovalCheckResult
    {
        NotConfirmed,
        ConfirmedRemoved,
        QueryFailed,
    }

    private async Task<RemovalCheckResult> CheckRemovalStatusAsync(InstalledPackageInfo info, CancellationToken cancellationToken)
    {
        if (_packages is not IPluginPackageSyncHistory history)
        {
            return RemovalCheckResult.NotConfirmed;
        }

        try
        {
            var path = Path.Combine(info.Directory, PackagePipeline.SyncedMarkerFileName);
            if (!File.Exists(path))
            {
                return RemovalCheckResult.NotConfirmed;
            }

            var marker = (await File.ReadAllTextAsync(path, cancellationToken)).Trim();
            var parts = marker.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2
                || !Guid.TryParseExact(parts[0], "N", out var generation)
                || !string.Equals(info.Sha256, parts[1], StringComparison.OrdinalIgnoreCase))
            {
                return RemovalCheckResult.NotConfirmed;
            }

            return await history.WasPluginRemovedAsync(info.Id, info.Version, generation, cancellationToken)
                ? RemovalCheckResult.ConfirmedRemoved
                : RemovalCheckResult.NotConfirmed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PluginLog.PackageStoreFailed(_logger, info.Id, ex.Message);
            return RemovalCheckResult.QueryFailed;
        }
    }

    private static async Task WriteMetadataOnlyAsync(string directory, InstalledPackageInfo info, CancellationToken cancellationToken)
    {
        var path = Path.Combine(directory, PackagePipeline.MetadataFileName);
        var temp = Path.Combine(directory, $".{PackagePipeline.MetadataFileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, info, InstalledPackageJsonContext.Default.InstalledPackageInfo, cancellationToken);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            PackagePipeline.TryDeleteFile(temp);
            throw;
        }
    }

    private static PluginInstallResult Failed(string code, string message, string? id = null, SemanticVersion? version = null, string? sha256 = null, PluginSignatureInfo? signature = null, IReadOnlyList<PluginAuditFinding>? findings = null)
    {
        var all = new List<PluginAuditFinding>(findings ?? []) { new(PluginAuditSeverity.Error, code, message) };
        return new PluginInstallResult(false, id, version, null, sha256, signature, all, false);
    }

    /// <summary>不可变部署与安装目录的前置检查；通过返回 <see langword="null"/>。</summary>
    private PluginInstallResult? Precheck(bool fromStore)
    {
        var settings = _options.Value;
        if (!settings.AllowRuntimeInstall && !fromStore)
        {
            return Failed("runtime-install-disabled", "不可变部署模式（Plugins:AllowRuntimeInstall=false）：不能安装插件，只能启停预置的插件");
        }

        return settings.InstallDirectory is { Length: > 0 } ? null : Failed("install-directory", "没有配置安装目录（Plugins:InstallDirectory）");
    }

    private async Task<PluginInstallResult> InstallCoreAsync(Stream package, string sourceName, PluginInstallOptions install, CancellationToken cancellationToken, bool fromStore = false)
    {
        if (Precheck(fromStore) is { } refused)
        {
            return refused;
        }

        // 1. 落到临时文件、算哈希、限大小
        using var spooled = await _pipeline.SpoolAsync(package, install.ExpectedSha256, sourceName, cancellationToken);
        return await InstallSpooledAsync(spooled, install, cancellationToken, fromStore);
    }

    private async Task<PluginInstallResult> InstallSpooledAsync(SpooledPackage spooled, PluginInstallOptions install, CancellationToken cancellationToken, bool fromStore = false)
    {
        if (spooled.Error is { } error)
        {
            return Failed(error.Code, error.Message, sha256: spooled.Sha256);
        }

        var settings = _options.Value;
        var root = settings.InstallDirectory!;
        var temp = spooled.FilePath;
        var sha256 = spooled.Sha256!;
        var sourceName = spooled.Source;

        // 2. 清单与布局：plugin.json 在包根，主程序集在 lib/{tfm}/
        PluginManifest manifest;
        string libPrefix;
        List<string> libEntries;
        try
        {
            var json = await PackagePipeline.ReadEntryTextAsync(temp, ManifestEntry, cancellationToken);
            if (json is null)
            {
                return Failed("layout", "包的根目录里没有 plugin.json（不是用 NetPress.Plugin.Sdk 打的包？）", sha256: sha256);
            }

            try
            {
                manifest = PluginManifest.Parse(json);
            }
            catch (PluginManifestException ex)
            {
                return Failed("manifest", "清单不合法：" + string.Join("；", ex.Errors), sha256: sha256);
            }
            catch (JsonException ex)
            {
                return Failed("manifest", "清单不是合法的 JSON：" + ex.Message, sha256: sha256);
            }

            var entries = PackagePipeline.ListEntries(temp);
            if (PackagePipeline.FindLibPrefix(entries, manifest.Assembly) is not { } prefix)
            {
                return Failed("layout", $"包里没有主程序集 lib/*/{manifest.Assembly}", manifest.Id, SemanticVersion.Parse(manifest.Version), sha256);
            }

            libPrefix = prefix;   // lib/net10.0/
            libEntries = [.. entries.Where(e =>
                !PackagePipeline.IsSkipped(e)
                && (e.StartsWith(libPrefix, StringComparison.OrdinalIgnoreCase)
                    || (!e.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) && e.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))))];
            var strayedDlls = libEntries.Where(e =>
                !e.StartsWith(libPrefix, StringComparison.OrdinalIgnoreCase)
                && !e.StartsWith("runtimes/", StringComparison.OrdinalIgnoreCase)
                && e.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToList();
            if (strayedDlls.Count > 0)
            {
                return Failed("layout", $"插件包不能在 {libPrefix} 与 runtimes/ 之外放置程序集：{strayedDlls[0]}", manifest.Id, SemanticVersion.Parse(manifest.Version), sha256);
            }
        }
        catch (InvalidDataException ex)
        {
            return Failed("layout", "不是合法的 nupkg / zip 包：" + ex.Message, sha256: sha256);
        }

        var version = SemanticVersion.Parse(manifest.Version);
        var findings = new List<PluginAuditFinding>();

        // 3. 签名与市场强身份核验（市场包的身份不一致属于安全阻断，不可被 Force 越过）
        var signature = await _pipeline.VerifySignatureAsync(temp, findings, cancellationToken);
        var nuspec = await PackagePipeline.ReadNuspecAsync(temp, cancellationToken);
        var packageId = nuspec?.Id;
        if (findings.Any(static f => f.Severity == PluginAuditSeverity.Error && f.Code == "signature"))
        {
            return new PluginInstallResult(false, manifest.Id, version, null, sha256, signature, findings, false);
        }

        if (spooled.StrictIdentity)
        {
            var normalizedVersion = version.ToNormalizedString();
            if (!string.Equals(manifest.Id, spooled.ExpectedId, StringComparison.OrdinalIgnoreCase))
            {
                return Failed("package-mismatch", $"市场包内 plugin.json 的 ID（{manifest.Id}）与市场索引期望的 {spooled.ExpectedId} 不一致", manifest.Id, version, sha256, signature, findings);
            }

            if (!string.Equals(normalizedVersion, spooled.ExpectedVersion, StringComparison.OrdinalIgnoreCase))
            {
                return Failed("package-mismatch", $"市场包内 plugin.json 的版本（{normalizedVersion}）与市场索引期望的 {spooled.ExpectedVersion} 不一致", manifest.Id, version, sha256, signature, findings);
            }

            if (nuspec is null
                || !string.Equals(nuspec.Id, spooled.ExpectedId, StringComparison.OrdinalIgnoreCase)
                || !SemanticVersion.TryParse(nuspec.Version, out var nuspecVersion)
                || !string.Equals(nuspecVersion.ToNormalizedString(), spooled.ExpectedVersion, StringComparison.OrdinalIgnoreCase))
            {
                return Failed("package-mismatch", $"市场包内 nuspec 身份（{nuspec?.Id ?? "缺失"} {nuspec?.Version ?? "-"}）与市场索引期望的 {spooled.ExpectedId} {spooled.ExpectedVersion} 不一致", manifest.Id, version, sha256, signature, findings);
            }

            if (spooled.ExpectedSize is { } expectedSize && spooled.Length != expectedSize)
            {
                return Failed("package-mismatch", $"市场包大小（{spooled.Length} 字节）与市场索引期望的 {expectedSize} 字节不一致", manifest.Id, version, sha256, signature, findings);
            }
        }

        // 4. 审计、解包、共享库保存与热切换（fromStore=true 时已由 SyncLockedAsync 持站点写锁，不得重入）
        if (fromStore)
        {
            return await CommitSpooledLockedAsync(cancellationToken);
        }

        return await _mutationLock.ExecuteAsync(
            "plugin-install",
            (_, ct) => CommitSpooledLockedAsync(ct),
            cancellationToken);

        async Task<PluginInstallResult> CommitSpooledLockedAsync(CancellationToken ct)
        {
            var sharedCopies = new HashSet<string>(StringComparer.Ordinal);
            await AuditAsync(temp, manifest, libEntries, install, findings, sharedCopies, ct);
            if (!install.Force && findings.Any(static f => f.Severity == PluginAuditSeverity.Error))
            {
                return new PluginInstallResult(false, manifest.Id, version, null, sha256, signature, findings, false);
            }

            // 5. 解包：lib/{tfm}/… 平铺到根，其余原样；共享程序集的副本不解；先解到暂存目录、带上包副本与 install.json 再整体换上
            var target = Path.Combine(root, manifest.Id, version.ToNormalizedString());
            var metadata = new InstalledPackageInfo
            {
                Id = manifest.Id,
                Version = version.ToNormalizedString(),
                Sha256 = sha256,
                InstalledAt = _time.GetUtcNow(),
                Source = sourceName,
                Signer = signature?.Subject,
                Fingerprint = signature?.Fingerprint,
                PackageId = packageId,
            };
            var overwrite = !fromStore && !install.KeepPreviousVersions;
            var candidates = overwrite ? _catalog.Find(manifest.Id) : [];
            var oldPackages = candidates.Where(static p => p.Origin == PluginOrigin.Installed).ToList();
            var store = !fromStore && settings.SyncPackages ? _packages : null;
            var persisted = overwrite ? await _descriptors.LoadAsync(ct) : null;
            var current = persisted ?? (overwrite && _shells.IsReady ? _shells.Current.Descriptor : null);
            var active = current?.Plugins.FirstOrDefault(p => p.Id == manifest.Id);
            var activePackage = active is { Id: not null } selected && candidates.Count > 0
                ? candidates.FirstOrDefault(p => p.Version == selected.Version) ?? candidates[0]
                : null;
            var replacesActive = active is { Id: not null } && (activePackage is null || activePackage.Origin is PluginOrigin.Installed or PluginOrigin.Bundled);
            ShellChangeResult? switched = null;
            IReadOnlyList<StoredPackageInfo> stored = [];
            var extracted = await _pipeline.ExtractAsync(temp, target, new PackageExtractOptions
            {
                LibPrefix = libPrefix,
                Excluded = sharedCopies,
                Metadata = metadata,
                Apply = overwrite ? () => ApplyOverwriteAsync(ct) : store is not null ? () => ApplyKeepPreviousAsync(ct) : null,
            }, ct);
            if (!extracted.Succeeded)
            {
                await _catalog.RefreshAsync(CancellationToken.None);
                return new PluginInstallResult(false, manifest.Id, version, null, sha256, signature, [.. findings, extracted.Error!], false) { Switched = switched };
            }

            if (store is not null)
            {
                await MarkStoredAsync(target, metadata, ct);
            }

            if (overwrite)
            {
                await RemoveSupersededAsync(metadata, oldPackages, store, stored, findings);
            }

            await _catalog.RefreshAsync(CancellationToken.None);
            var warnings = findings.Count(static f => f.Severity == PluginAuditSeverity.Warning);
            var installedVersion = version.ToNormalizedString();
            PluginLog.PluginInstalled(_logger, manifest.Id, installedVersion, sourceName, warnings);
            return new PluginInstallResult(true, manifest.Id, version, target, sha256, signature, findings, extracted.Replaced || oldPackages.Count > 0 || stored.Any(p => p.Id == manifest.Id)) { Switched = switched };

            async Task<PluginAuditFinding?> ApplyKeepPreviousAsync(CancellationToken applyCt)
            {
                try
                {
                    await SaveToStoreAsync(store!, spooled, metadata, applyCt);
                    return null;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    PluginLog.PackageStoreFailed(_logger, metadata.Id, ex.Message);
                    return new PluginAuditFinding(PluginAuditSeverity.Error, "package-store", ex.Message);
                }
            }

            async Task<PluginAuditFinding?> ApplyOverwriteAsync(CancellationToken applyCt)
            {
                if (store is not null)
                {
                    try
                    {
                        stored = await store.ListAsync(applyCt);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && !replacesActive && persisted is null)
                    {
                        // 新装时数据层可能还没有建表，仍允许在建站前预置包。
                        PluginLog.PackageStoreFailed(_logger, metadata.Id, ex.Message);
                        return null;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        PluginLog.PackageStoreFailed(_logger, metadata.Id, ex.Message);
                        return new PluginAuditFinding(PluginAuditSeverity.Error, "package-store", ex.Message);
                    }
                }

                var previous = replacesActive ? stored.FirstOrDefault(p => p.Id == metadata.Id && p.Version == metadata.Version) : null;
                Stream? backup = null;
                if (previous is not null)
                {
                    try
                    {
                        backup = await store!.OpenAsync(previous.Id, previous.Version, applyCt);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        PluginLog.PackageStoreFailed(_logger, metadata.Id, ex.Message);
                        return new PluginAuditFinding(PluginAuditSeverity.Error, "package-store", ex.Message);
                    }
                }

                await using var previousContent = backup;
                if (previous is not null && previousContent is null)
                {
                    return new PluginAuditFinding(PluginAuditSeverity.Error, "package-store", $"无法读取当前保存的插件包 {metadata.Id} {metadata.Version}");
                }

                var saved = false;
                var applied = false;
                try
                {
                    if (store is not null)
                    {
                        try
                        {
                            await SaveToStoreAsync(store, spooled, metadata, applyCt);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            PluginLog.PackageStoreFailed(_logger, metadata.Id, ex.Message);
                            return new PluginAuditFinding(PluginAuditSeverity.Error, "package-store", ex.Message);
                        }

                        saved = true;
                    }

                    if (replacesActive)
                    {
                        var next = current! with
                        {
                            Version = current.Version + 1,
                            Plugins = [.. current.Plugins.Select(p => p.Id == manifest.Id ? new PluginRef(p.Id, version) : p)],
                        };
                        // 当前包仍在，候选 Shell 用新版运行插件迁移。成功后才持久化并发布。
                        switched = await ShellSwitch.ApplyAsync(_shells, persisted is not null ? _descriptors : null, next, applyCt);
                        if (!switched.Succeeded)
                        {
                            return new PluginAuditFinding(PluginAuditSeverity.Error, "activation", $"无法切换到 {metadata.Id} {metadata.Version}（{switched.Step ?? switched.Kind.ToString()}）：{switched.Message}");
                        }
                    }

                    applied = true;
                    return null;
                }
                finally
                {
                    if (saved && !applied)
                    {
                        await RestoreStoreAsync(store!, metadata, previous, previousContent);
                    }
                }
            }
        }
    }

    private static async Task SaveToStoreAsync(IPluginPackageStore store, SpooledPackage spooled, InstalledPackageInfo metadata, CancellationToken cancellationToken)
    {
        await using var content = spooled.OpenRead();
        await store.SaveAsync(new StoredPackageInfo(metadata.Id, metadata.Version, metadata.Sha256, metadata.Source, metadata.Signer, metadata.Fingerprint, metadata.InstalledAt, content.Length), content, cancellationToken);
    }

    private async Task RestoreStoreAsync(IPluginPackageStore store, InstalledPackageInfo metadata, StoredPackageInfo? previous, Stream? previousContent)
    {
        try
        {
            if (previous is not null && previousContent is not null)
            {
                await store.SaveAsync(previous, previousContent, CancellationToken.None);
            }
            else
            {
                await store.RemoveAsync(metadata.Id, metadata.Version, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            PluginLog.PackageStoreFailed(_logger, metadata.Id, ex.Message);
        }
    }

    /// <summary>覆盖只清理旧包。插件数据、激活记录与卸载回调不参与。</summary>
    private async Task RemoveSupersededAsync(InstalledPackageInfo metadata, IReadOnlyList<PluginDescriptor> oldPackages, IPluginPackageStore? store, IReadOnlyList<StoredPackageInfo> stored, List<PluginAuditFinding> findings)
    {
        if (store is not null)
        {
            foreach (var old in stored.Where(p => p.Id == metadata.Id && p.Version != metadata.Version))
            {
                try
                {
                    await store.RemoveAsync(metadata.Id, old.Version, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    PluginLog.PackageStoreFailed(_logger, metadata.Id, ex.Message);
                    findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "package-store", $"无法清理共享存储中的旧包 {old.Version}：{ex.Message}"));
                }
            }
        }

        foreach (var old in oldPackages.Where(p => p.Version.ToNormalizedString() != metadata.Version))
        {
            if (!_pipeline.TryDeleteDirectory(old.Directory))
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "locked", $"暂时无法清理旧包 {old.Key}"));
            }
        }
    }

    /// <summary>插件专有的审计（宿主版本、依赖、冲突、导出），再走通用的程序集审计（共享副本、SDK 版本、漏洞库）。</summary>
    private async Task AuditAsync(string path, PluginManifest manifest, IReadOnlyList<string> libEntries, PluginInstallOptions install, List<PluginAuditFinding> findings, HashSet<string> sharedCopies, CancellationToken cancellationToken)
    {
        // 宿主版本
        if (manifest.Requires.TryGetValue("netpress", out var constraint) && VersionConstraint.TryParse(constraint, out var range) && range is not null && !VersionConstraint.Satisfies(range, NetPressVersion.Current))
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "host-version", $"要求 NetPress {constraint}，当前是 {NetPressVersion.Current}"));
        }

        // 依赖与冲突（看插件目录里有没有、站点描述里启用了什么）
        await _catalog.RefreshAsync(cancellationToken);
        foreach (var (id, dependencyConstraint) in manifest.Dependencies)
        {
            var candidates = _catalog.Find(id);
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
            if (_catalog.Find(id).Count == 0)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Info, "optional-dependency-missing", $"可选依赖 {id} 没有安装，相关功能不可用"));
            }
        }

        var current = await _descriptors.LoadAsync(cancellationToken);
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

        await _pipeline.AuditAssembliesAsync(path, libEntries, manifest.Assembly, install.Audit, findings, sharedCopies, cancellationToken);
    }
}
