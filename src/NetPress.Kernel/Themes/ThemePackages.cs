using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NuGet.Versioning;

namespace NetPress.Kernel.Themes;

/// <summary>随部署目录里的主题清单损坏时，后台仍能显示其目录名和已知的主题名称。</summary>
public sealed record BundledThemeProblem(string Id, string Name);

/// <summary>主题目录提供给后台的只读诊断。</summary>
public interface IBundledThemeDiagnostics
{
    /// <summary>列出清单缺失、无效或 ID 与目录名不一致的随部署主题。</summary>
    IEnumerable<BundledThemeProblem> InvalidBundledManifests();
}

/// <summary>共享包存储记录每次安装的唯一标识。同一代可以升级，显式卸载后重装会产生新的标识。</summary>
public interface IThemePackageSyncHistory
{
    /// <summary>确认指定内容仍在共享库，返回该次安装的标识；找不到这份包时返回空。</summary>
    Task<Guid?> ObserveAsync(string themeId, string sha256, CancellationToken cancellationToken);

    /// <summary>仅当这次安装已被明确卸载且当前无同 ID 包时返回真。</summary>
    Task<bool> WasRemovedAsync(string themeId, Guid generation, CancellationToken cancellationToken);

    /// <summary>返回共享主题包与代次表的确定性变更令牌（用于 <c>ShellDescriptorWatcher</c> 独立检测主题包增删或同版本内容变更）；尚未建表或不支持时返回 <see langword="null"/>。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>确定性令牌。</returns>
    Task<string?> GetThemeGenerationTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}

/// <summary>主题从哪来。</summary>
public enum ThemeOrigin
{
    /// <summary>随部署的（<c>Themes:Path</c>，只读，不能删）。</summary>
    Bundled,

    /// <summary>上传或从源装进安装根的（<c>Themes:InstallDirectory</c>）；同 ID 时遮住随部署的。</summary>
    Installed,
}

/// <summary>主题包的安装选项。</summary>
public sealed class ThemeInstallOptions
{
    /// <summary>期望的 SHA-256（十六进制）；给了就必须一致，<see cref="Force"/> 也越不过。</summary>
    public string? ExpectedSha256 { get; set; }

    /// <summary>越过审计错误（签名、哈希、保留 ID、已存在、带程序集但无权这几项除外）。</summary>
    public bool Force { get; set; }

    /// <summary>是否审计（宿主版本、程序集的 SDK 版本、共享副本、漏洞库）。</summary>
    public bool Audit { get; set; } = true;

    /// <summary>从源安装或批量升级时指定源名；<see langword="null"/> 依次试全部源（<c>Plugins:Sources</c>）。</summary>
    public string? Source { get; set; }

    /// <summary>同 ID 已装（或随部署）时直接替换（升级或降级）；为 <see langword="false"/> 时结果是 <see cref="ThemeInstallOutcome.Exists"/>，上传的包暂存待确认。</summary>
    public bool Replace { get; set; }

    /// <summary>批量升级时固定管理员选中的目标版本。仅当它仍高于安装版本，且取回的清单确实是该版本时才替换。</summary>
    public SemanticVersion? UpgradeTarget { get; set; }

    /// <summary>
    /// 包里带程序集时是否允许。带程序集等于在站点上执行代码，所以缺省不允许：后台与 REST 按用户有没有 <c>site:plugins</c> 打开，
    /// 命令行（服务器上的运维）与已装主题的同步、更新这类内部路径显式打开。
    /// </summary>
    public bool AllowAssembly { get; set; }
}

/// <summary>一次安装的结果种类（对应 WordPress 升级器的几种结局）。</summary>
public enum ThemeInstallOutcome
{
    /// <summary>失败（见 <see cref="ThemeInstallResult.Findings"/>）。</summary>
    Failed,

    /// <summary>新装（「主题安装成功。」）。</summary>
    Installed,

    /// <summary>替换成更高版本（「主题升级成功。」）。</summary>
    Updated,

    /// <summary>替换成更低版本（「主题降级成功。」）。</summary>
    Downgraded,

    /// <summary>同版本重装。</summary>
    Reinstalled,

    /// <summary>同 ID 已装且没要求替换：包已暂存（<see cref="ThemeInstallResult.PendingId"/>），等「使用上传的版本替换已安装版本」或「取消并返回」。</summary>
    Exists,
}

/// <summary>主题包清单里与比较表有关的几项（WordPress 覆盖页的「已安装 / 主题已上传」两列）。</summary>
/// <param name="Id">主题 ID。</param>
/// <param name="Name">主题名称。</param>
/// <param name="Version">版本。</param>
/// <param name="Author">作者。</param>
/// <param name="Parent">父主题。</param>
/// <param name="RequiresNetPress">所需的 NetPress 版本约束。</param>
/// <param name="RequiresPlugins">必需插件：ID → 版本约束。</param>
/// <param name="HasAssembly">是否带程序集。</param>
public sealed record ThemePackageHeader(string Id, string Name, string Version, string? Author, string? Parent, string? RequiresNetPress, IReadOnlyDictionary<string, string> RequiresPlugins, bool HasAssembly);

/// <summary>主题包安装（或更新、替换）的结果。</summary>
/// <param name="Succeeded">是否装上了。</param>
/// <param name="Outcome">结局。</param>
/// <param name="Id">主题 ID（清单读得出来时）。</param>
/// <param name="Version">版本。</param>
/// <param name="Directory">解到的目录。</param>
/// <param name="Sha256">包的 SHA-256。</param>
/// <param name="Signature">签名信息（nupkg 且已签名时）。</param>
/// <param name="Findings">审计发现。</param>
public sealed record ThemeInstallResult(bool Succeeded, ThemeInstallOutcome Outcome, string? Id, SemanticVersion? Version, string? Directory, string? Sha256, PluginSignatureInfo? Signature, IReadOnlyList<PluginAuditFinding> Findings)
{
    /// <summary>上传的包的清单摘要（读得出清单时）。</summary>
    public ThemePackageHeader? Uploaded { get; init; }

    /// <summary>已装的同 ID 主题的清单摘要（有时）。</summary>
    public ThemePackageHeader? Current { get; init; }

    /// <summary><see cref="ThemeInstallOutcome.Exists"/> 时暂存的包，<c>ReplaceAsync</c> / <c>DiscardAsync</c> 用；两小时后过期。</summary>
    public string? PendingId { get; init; }

    /// <summary>替换会不会被挡住（新包要求的 NetPress 版本不满足等，同 WordPress「主题无法更新，原因如下：」）；为 <see langword="false"/> 时界面不给替换按钮。</summary>
    public bool CanReplace { get; init; }

    /// <summary>更新的是当前主题链上的主题时，重建 Shell 的结果；没重建为 <see langword="null"/>。</summary>
    public ShellChangeResult? Shell { get; init; }

    /// <summary>错误级的发现。</summary>
    public IEnumerable<PluginAuditFinding> Errors => Findings.Where(static f => f.Severity == PluginAuditSeverity.Error);
}

/// <summary>
/// 主题包的安装、替换、更新与删除（第 5 周，复用插件包那套：签名、哈希、大小上限、不可变部署、源与共享存储都读 <c>Plugins:*</c>）。
/// 宿主单例，由主题子系统实现并转进每个 Shell；后台、REST、命令行都用它。
/// </summary>
/// <remarks>
/// 包是 <c>.zip</c>（<c>theme.json</c> 在根或唯一一层顶级目录下，同 WordPress）或 <c>.nupkg</c>（<c>theme.json</c> 在包根，可签名，主题源用）。
/// 解到 <c>{InstallRoot}/{id}/{version}_{sha8}/</c>，再原子改 <c>{id}/current</c> 指针，旧目录等旧 Shell 回收后再删（Windows 文件锁）。
/// 更新的是当前主题链上的主题时重建 Shell（描述版本 + 1，其他节点跟着重建）；构建失败就把指针改回去。
/// 安装、替换、更新都不替主题启用插件（新版本要的插件没启用只给警告）：随主题启用插件只在启用主题时、由有 <c>site:plugins</c> 的人做（<see cref="ShellChanges.ActivateThemeAsync(string, bool, CancellationToken)"/>）。
/// </remarks>
public interface IThemeInstaller : IPackageSynchronizer
{
    /// <summary>安装根；没配为 <see langword="null"/>（不能装）。</summary>
    string? InstallRoot { get; }

    /// <summary>能不能在运行时装、删、更新（安装根有值且没开不可变部署）。</summary>
    bool CanInstall { get; }

    /// <summary>安装一个上传的包。</summary>
    /// <param name="package">包内容（zip 或 nupkg）。</param>
    /// <param name="options">选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<ThemeInstallResult> InstallAsync(Stream package, ThemeInstallOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>从源装（包 ID = 主题 ID；下载后必须是主题包）。</summary>
    /// <param name="packageId">包 ID。</param>
    /// <param name="version">版本；<see langword="null"/> 取最新稳定版。</param>
    /// <param name="options">选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<ThemeInstallResult> InstallAsync(string packageId, string? version = null, ThemeInstallOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 从地址安装：下载地址指向的主题包静态文件（zip 或 nupkg，<see cref="PackagePipeline.DownloadAsync"/>：只认 http / https，缺省不连本机与内网地址，
    /// 期望哈希取 <see cref="ThemeInstallOptions.ExpectedSha256"/>），再同上传的包一样审计、暂存或换上。来源记成地址：同上传的一样没有源可以查更新。
    /// 先做前置检查：不能在运行时装时不下载。
    /// </summary>
    /// <param name="url">包文件的地址。</param>
    /// <param name="options">选项（<see cref="ThemeInstallOptions.Source"/> 不用）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果；下载失败的码见 <see cref="PackagePipeline.DownloadAsync"/>。</returns>
    Task<ThemeInstallResult> InstallFromUrlAsync(Uri url, ThemeInstallOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>用暂存的包替换已装的同 ID 主题（WordPress「使用上传的版本替换已安装版本」）。</summary>
    /// <param name="pendingId">暂存 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果；暂存已过期或不存在时失败（码 <c>pending-expired</c>）。</returns>
    Task<ThemeInstallResult> ReplaceAsync(string pendingId, CancellationToken cancellationToken = default) =>
        ReplaceAsync(pendingId, allowAssembly: false, cancellationToken);

    /// <summary>用暂存的包替换已装的同 ID 主题，按当前调用者权限校验是否允许携带程序集。</summary>
    /// <param name="pendingId">暂存 ID。</param>
    /// <param name="allowAssembly">是否允许携带程序集。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果；暂存已过期或不存在时失败（码 <c>pending-expired</c>）。</returns>
    Task<ThemeInstallResult> ReplaceAsync(string pendingId, bool allowAssembly, CancellationToken cancellationToken = default);

    /// <summary>丢掉暂存的包（「取消并返回」）。</summary>
    /// <param name="pendingId">暂存 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    Task<bool> DiscardAsync(string pendingId, CancellationToken cancellationToken = default);

    /// <summary>在源里搜主题包（NuGet packageType <c>NetPressTheme</c>，或标签 <c>netpress-theme</c>）。</summary>
    /// <param name="query">关键词。</param>
    /// <param name="take">最多几条。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包。</returns>
    Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take = 20, CancellationToken cancellationToken = default);

    /// <summary>安装根里当前生效的主题包（每个 ID 一条，读 <c>current</c> 指向目录的 <c>install.json</c>）。</summary>
    /// <returns>已安装的主题包。</returns>
    IReadOnlyList<InstalledPackageInfo> Installed();

    /// <summary>
    /// 删除装进安装根的主题（WordPress 的删除：只删文件，数据默认保留）。失败码：<c>immutable</c>、<c>install-directory</c>、<c>not-installed</c>、
    /// <c>bundled</c>（随部署的不能删）、<c>active</c>（当前主题）、<c>parent-of-active</c>（「您不能删除有已启用子主题的主题。」）、<c>locked</c>（文件被占用）。
    /// 删掉遮住随部署主题的安装副本后，随部署的同名主题重新出现。
    /// </summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="deleteData">连这个主题的设置、模板覆盖、区域一起删。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<PluginUninstallResult> DeleteAsync(string themeId, bool deleteData = false, CancellationToken cancellationToken = default);

    /// <summary>上次检查到的可用更新（只查从源装的已安装主题，上传的、从地址装的与随部署的不查）。</summary>
    IReadOnlyList<PluginUpdateInfo> Available { get; }

    /// <summary>查一遍更新。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可用更新。</returns>
    Task<IReadOnlyList<PluginUpdateInfo>> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>从源更新到指定版本（缺省最新）：等于按包 ID 装并替换；允许带程序集（受信的调用方：命令行）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="version">版本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<ThemeInstallResult> UpdateAsync(string themeId, string? version = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 从源更新到指定版本（缺省最新）：等于按包 ID 装并替换。取 <paramref name="options"/> 的 <see cref="ThemeInstallOptions.AllowAssembly"/>、
    /// <see cref="ThemeInstallOptions.Audit"/>、<see cref="ThemeInstallOptions.Force"/>（替换总是开着，期望哈希与源名不用）：
    /// 新版本带程序集而调用方无权（没有 <c>site:plugins</c>）时失败（码 <c>assembly-not-allowed</c>），后台与 REST 必须传。
    /// </summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="version">版本。</param>
    /// <param name="options">选项；<see langword="null"/> 同上一个重载。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<ThemeInstallResult> UpdateAsync(string themeId, string? version, ThemeInstallOptions? options, CancellationToken cancellationToken = default);
}

/// <summary>删主题时连带删它的数据（设置 <c>netpress.theme.{id}</c>、<c>theme_templates</c>、<c>theme_regions</c>）。主题子系统实现。</summary>
public interface IThemeDataEraser
{
    /// <summary>删除。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务。</returns>
    Task EraseAsync(string themeId, CancellationToken cancellationToken = default);
}
