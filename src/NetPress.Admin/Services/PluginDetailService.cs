using Microsoft.Extensions.Options;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Plugins;
using NetPress.Shells;

namespace NetPress.Admin.Services;

/// <summary>依赖 / 可选依赖 / 冲突里的一项（35 P21「依赖关系」）。<see cref="Satisfied"/> 对依赖与可选依赖表示「已启用且版本满足约束」；对冲突表示「没有冲突」。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Name">名称；目录里找不到为 <see langword="null"/>。</param>
/// <param name="Constraint">版本约束原文。</param>
/// <param name="Installed">插件目录里能找到（任意版本）。</param>
/// <param name="Enabled">是否已启用。</param>
/// <param name="EnabledVersion">已启用的版本；未启用为 <see langword="null"/>。</param>
/// <param name="Satisfied">见类型说明。</param>
public sealed record PluginDetailRelation(string Id, string? Name, string Constraint, bool Installed, bool Enabled, string? EnabledVersion, bool Satisfied);

/// <summary>已安装版本表（35 P21「版本与更新」）的一行。</summary>
/// <param name="Version">版本。</param>
/// <param name="InstalledAt">安装时间。</param>
/// <param name="Source">来源（<c>upload</c> 或插件源名）。</param>
/// <param name="Sha256">包文件的 SHA-256。</param>
/// <param name="Signer">签名者；未签名为 <see langword="null"/>。</param>
/// <param name="IsEnabled">是否正是当前启用的版本。</param>
public sealed record PluginDetailVersion(string Version, DateTimeOffset InstalledAt, string Source, string Sha256, string? Signer, bool IsEnabled);

/// <summary>插件详情页（35 P21）的数据：<see cref="PluginDetailService.LoadAsync"/> 按 <c>?version=</c> 选清单来源。</summary>
public sealed record PluginDetailModel
{
    /// <summary>插件 ID。</summary>
    public required string Id { get; init; }

    /// <summary>名称（取显示清单的 <c>name</c>）。</summary>
    public required string Name { get; init; }

    /// <summary>正在显示清单的那个版本（不一定是启用的版本，受 <c>?version=</c> 影响）。</summary>
    public required string DisplayVersion { get; init; }

    /// <summary>一句话描述。</summary>
    public string? Description { get; init; }

    /// <summary>来源：<c>builtin</c> / <c>development</c> / <c>installed</c> / <c>bundled</c>。</summary>
    public required string Origin { get; init; }

    /// <summary>内置模块：不能卸载、不能设自动更新、不会被熔断（35 §D P19–P21）。</summary>
    public bool IsBuiltIn => string.Equals(Origin, "builtin", StringComparison.Ordinal);

    /// <summary>当前查看的是可卸载的安装包。</summary>
    public bool IsInstalled => string.Equals(Origin, "installed", StringComparison.Ordinal);

    /// <summary>是否已启用。</summary>
    public bool Enabled { get; init; }

    /// <summary>已启用的版本；未启用为 <see langword="null"/>。</summary>
    public string? EnabledVersion { get; init; }

    /// <summary>当前用户可以访问的插件设置页。</summary>
    public string? SettingsUrl { get; init; }

    /// <summary>依赖它的已启用插件（含间接依赖）。</summary>
    public IReadOnlyList<string> Dependents { get; init; } = [];

    /// <summary>是否被熔断暂停。</summary>
    public bool Suspended { get; init; }

    /// <summary>暂停原因。</summary>
    public string? SuspendedReason { get; init; }

    /// <summary>暂停时间。</summary>
    public DateTimeOffset? SuspendedAt { get; init; }

    /// <summary>是否开了自动更新。</summary>
    public bool AutoUpdate { get; init; }

    /// <summary>可用更新的版本号；没有为 <see langword="null"/>。</summary>
    public string? UpdateAvailable { get; init; }

    /// <summary>源上存在但不兼容当前宿主版本的更高版本提示；没有为 <see langword="null"/>。</summary>
    public PluginIncompatibleUpdateInfo? IncompatibleUpdate { get; init; }

    /// <summary>因观察期故障回滚而被自动更新抑制的版本；没有为 <see langword="null"/>。</summary>
    public string? SuppressedVersion { get; init; }

    /// <summary>上次检查更新的时间。</summary>
    public DateTimeOffset? UpdateCheckedAt { get; init; }

    /// <summary>观察期截止；不在观察期为 <see langword="null"/>。</summary>
    public DateTimeOffset? ObservationUntil { get; init; }

    /// <summary>观察期的回滚目标（更新前的版本）。</summary>
    public string? ObservationFrom { get; init; }

    /// <summary>回滚目标：观察期内取更新前的版本，否则取激活状态记的上一版本。</summary>
    public string? RollbackTarget { get; init; }

    /// <summary>已安装包覆盖了随附版本且当前部署允许恢复随附版本。</summary>
    public bool CanRestoreBundled { get; init; }

    /// <summary>随附版本号。</summary>
    public string? BundledVersion { get; init; }

    /// <summary>历史上传或无源安装包可显式认领到命名插件源。</summary>
    public bool CanClaimSource { get; init; }

    /// <summary>可供认领的已配置命名源名称。</summary>
    public IReadOnlyList<string> ClaimableSources { get; init; } = [];

    /// <summary>作者。</summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>许可证。</summary>
    public string? License { get; init; }

    /// <summary>主页地址。</summary>
    public string? Homepage { get; init; }

    /// <summary>分类。</summary>
    public string? Category { get; init; }

    /// <summary>翻译域。</summary>
    public string? TextDomain { get; init; }

    /// <summary>对宿主版本的要求；没声明为 <see langword="null"/>。</summary>
    public string? HostRequirement { get; init; }

    /// <summary>宿主版本要求是否满足。</summary>
    public bool HostRequirementSatisfied { get; init; }

    /// <summary>当前宿主版本。</summary>
    public string HostVersion { get; init; } = "";

    /// <summary>必需依赖。</summary>
    public IReadOnlyList<PluginDetailRelation> Dependencies { get; init; } = [];

    /// <summary>可选依赖。</summary>
    public IReadOnlyList<PluginDetailRelation> OptionalDependencies { get; init; } = [];

    /// <summary>冲突。</summary>
    public IReadOnlyList<PluginDetailRelation> Conflicts { get; init; } = [];

    /// <summary>导出的契约程序集。</summary>
    public IReadOnlyList<string> Exports { get; init; } = [];

    /// <summary>替换的核心服务接口。</summary>
    public IReadOnlyList<string> Replaces { get; init; } = [];

    /// <summary>权限声明。</summary>
    public IReadOnlyList<string> Permissions { get; init; } = [];

    /// <summary>已安装的各版本（装了不等于启用）。</summary>
    public IReadOnlyList<PluginDetailVersion> Installed { get; init; } = [];

    /// <summary>当前部署允许卸载该插件的包。</summary>
    public bool CanUninstallPackages { get; init; }

    /// <summary>插件目录里能切换查看的各版本（给头部的版本选择器）。</summary>
    public IReadOnlyList<string> AvailableVersions { get; init; } = [];
}

/// <summary>
/// 插件详情页（35 P21）：汇总 <see cref="IPluginCatalog"/>（清单）、<see cref="IPluginStateStore"/>（激活状态 / 熔断）、
/// <see cref="IPluginUpdater"/>（可用更新 / 观察期）、<see cref="IPluginInstaller"/>（已安装版本表）与站点描述（是否启用、依赖它的插件）。
/// 请求作用域；不碰站点描述与插件状态（只读，写操作都走 <c>POST /admin/_actions/plugins</c>）。
/// </summary>
public sealed class PluginDetailService(IPluginCatalog catalog, IPluginStateStore states, IPluginUpdater updater,
    IPluginInstaller installer, ShellBuildContext context, IOptions<PluginOptions> options, IAdminSettingsRegistry settingsPages,
    IAdminPageRegistry modulePages, AdminContext admin)
{
    /// <summary>加载详情；<paramref name="version"/> 给了且是已安装的版本就按它显示清单，否则按启用的版本，都没有就取目录给出的第一个。</summary>
    /// <param name="id">插件 ID。</param>
    /// <param name="version">查询串 <c>?version=</c>；可为 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>详情；插件不存在为 <see langword="null"/>。</returns>
    public async Task<PluginDetailModel?> LoadAsync(string id, string? version, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await catalog.RefreshAsync(cancellationToken);
        var candidates = catalog.Find(id);
        if (candidates.Count == 0)
        {
            return null;
        }

        var descriptor = context.Descriptor;
        var enabledRef = descriptor.Plugins.FirstOrDefault(p => p.Id == id);
        var isEnabled = enabledRef.Id is not null;   // PluginRef 是结构体：找不到给 default，按字段判断
        var enabledVersion = isEnabled ? enabledRef.Version.ToNormalizedString() : null;

        var selected = (version is { Length: > 0 } ? candidates.FirstOrDefault(c => c.Version.ToNormalizedString() == version) : null)
            ?? (isEnabled ? candidates.FirstOrDefault(c => c.Version == enabledRef.Version) : null)
            ?? candidates[0];
        var manifest = selected.Manifest;

        var all = await states.LoadAsync(cancellationToken);
        var state = all.GetValueOrDefault(id);
        var update = updater.Available.FirstOrDefault(u => u.Id == id);
        var incompatible = updater.Incompatible.FirstOrDefault(u => u.Id == id);
        var observation = await updater.FindObservationAsync(id, cancellationToken);
        var previous = observation?.From ?? state?.PreviousVersion;
        var installed = installer.Installed().Where(p => p.Id == id).OrderByDescending(static p => p.InstalledAt).ToList();
        var bundled = candidates.FirstOrDefault(static c => c.Origin == PluginOrigin.Bundled);
        var effectiveSources = options.Value.ResolveEffectiveSources();
        var claimableSources = effectiveSources
            .OrderByDescending(static s => s.IsMarketplace)
            .Select(static s => s.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var namedSources = claimableSources.ToHashSet(StringComparer.Ordinal);
        var activeInstalled = installed.FirstOrDefault(p => isEnabled && p.Version == enabledVersion) ?? (installed.Count > 0 ? installed[0] : null);
        var canClaimSource = options.Value.AllowRuntimeInstall
            && activeInstalled is not null
            && claimableSources.Count > 0
            && !namedSources.Contains(activeInstalled.Source);
        var settingsUrl = isEnabled
            ? PluginSettingsLinks.Resolve(settingsPages, modulePages, await admin.GetCapabilitiesAsync(cancellationToken)).GetValueOrDefault(id)
            : null;

        return new PluginDetailModel
        {
            Id = id,
            Name = manifest.Name,
            DisplayVersion = selected.Version.ToNormalizedString(),
            Description = manifest.Description,
            Origin = selected.Origin.ToString().ToLowerInvariant(),
            Enabled = isEnabled,
            EnabledVersion = enabledVersion,
            SettingsUrl = settingsUrl,
            Dependents = isEnabled ? PluginDependents.Of(catalog, descriptor, id) : [],
            Suspended = state?.IsSuspended ?? false,
            SuspendedReason = state?.SuspendedReason,
            SuspendedAt = state?.SuspendedAt,
            AutoUpdate = state?.AutoUpdate ?? false,
            UpdateAvailable = update?.Latest.ToNormalizedString(),
            IncompatibleUpdate = incompatible,
            SuppressedVersion = state?.SuppressedVersion?.ToNormalizedString(),
            UpdateCheckedAt = updater.LastCheckedAt ?? update?.CheckedAt ?? incompatible?.CheckedAt,
            ObservationUntil = observation?.Until,
            ObservationFrom = observation?.From.ToNormalizedString(),
            RollbackTarget = isEnabled && previous is not null && previous != enabledRef.Version && candidates.Any(p => p.Version == previous) ? previous.ToNormalizedString() : null,
            CanRestoreBundled = options.Value.AllowRuntimeInstall && bundled is not null && installed.Count > 0,
            BundledVersion = bundled?.Version.ToNormalizedString(),
            CanClaimSource = canClaimSource,
            ClaimableSources = claimableSources,
            Authors = manifest.Authors,
            License = manifest.License,
            Homepage = PluginInstallService.SafeExternalUrl(manifest.Homepage),
            Category = manifest.Category,
            TextDomain = manifest.TextDomain ?? id,
            HostRequirement = manifest.Requires.GetValueOrDefault("netpress"),
            HostRequirementSatisfied = HostRequirementSatisfied(manifest),
            HostVersion = NetPress.Kernel.NetPressVersion.Current.ToNormalizedString(),
            Dependencies = [.. manifest.Dependencies.Select(d => DescribeRelation(descriptor, d.Key, d.Value, conflict: false))],
            OptionalDependencies = [.. manifest.OptionalDependencies.Select(d => DescribeRelation(descriptor, d.Key, d.Value, conflict: false))],
            Conflicts = [.. manifest.Conflicts.Select(d => DescribeRelation(descriptor, d.Key, d.Value, conflict: true))],
            Exports = manifest.Exports,
            Replaces = manifest.Replaces,
            Permissions = manifest.Permissions,
            Installed = [.. installed.Select(p => new PluginDetailVersion(p.Version, p.InstalledAt, p.Source, p.Sha256, p.Signer, isEnabled && p.Version == enabledVersion))],
            CanUninstallPackages = options.Value.AllowRuntimeInstall && installed.Count > 0,
            AvailableVersions = [.. candidates.Select(static c => c.Version.ToNormalizedString()).Distinct(StringComparer.Ordinal)],
        };
    }

    private static bool HostRequirementSatisfied(PluginManifest manifest) =>
        !manifest.Requires.TryGetValue("netpress", out var constraint)
        || (VersionConstraint.TryParse(constraint, out var range) && range is not null && VersionConstraint.Satisfies(range, NetPress.Kernel.NetPressVersion.Current));

    /// <summary>依赖 / 可选依赖 / 冲突的一项。<paramref name="conflict"/> 为真时 <c>Satisfied</c> 表示「没有冲突」；否则表示「已启用且版本满足约束」。</summary>
    private PluginDetailRelation DescribeRelation(ShellDescriptor descriptor, string id, string constraint, bool conflict)
    {
        var found = catalog.Find(id);
        var enabledRef = descriptor.Plugins.FirstOrDefault(p => p.Id == id);
        var isEnabled = enabledRef.Id is not null;
        var inRange = isEnabled && VersionConstraint.TryParse(constraint, out var range) && range is not null && VersionConstraint.Satisfies(range, enabledRef.Version);
        var satisfied = conflict ? !inRange : inRange;
        return new PluginDetailRelation(id, found.Count > 0 ? found[0].Manifest.Name : null, constraint, found.Count > 0, isEnabled, isEnabled ? enabledRef.Version.ToNormalizedString() : null, satisfied);
    }
}

/// <summary>按登记顺序取用户可访问的设置页，插件标记的模块页优先。</summary>
internal static class PluginSettingsLinks
{
    internal static IReadOnlyDictionary<string, string> Resolve(IAdminSettingsRegistry settingsPages, IAdminPageRegistry modulePages,
        IReadOnlySet<string> capabilities)
    {
        var links = settingsPages.All.Where(page => capabilities.Contains(page.Capability))
            .GroupBy(static page => page.PluginId, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => AdminPaths.SettingsPage(group.First().Key), StringComparer.Ordinal);
        foreach (var group in modulePages.All.Where(page => page.IsPluginSettings && AdminContext.Satisfies(capabilities, page.Capabilities))
            .GroupBy(static page => page.PluginId, StringComparer.Ordinal))
        {
            links[group.Key] = group.First().Url;
        }

        return links;
    }
}
