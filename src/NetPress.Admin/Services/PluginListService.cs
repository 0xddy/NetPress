using System.Globalization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.UI;

namespace NetPress.Admin.Services;

/// <summary>插件列表的一行：同一插件 ID 展示已启用的版本，停用时展示目录推荐的版本。</summary>
public sealed record PluginListRow
{
    /// <summary>目录条目。</summary>
    public required PluginDescriptor Plugin { get; init; }

    /// <summary>已启用（该插件在当前站点运行时中）。</summary>
    public bool Enabled { get; init; }

    /// <summary>来源标签。</summary>
    public required string OriginLabel { get; init; }

    /// <summary>状态标签、色调、悬停说明。</summary>
    public required (string Label, NpTone Tone, string? Title) Status { get; init; }

    /// <summary>激活状态记录；没启用过为 <see langword="null"/>。</summary>
    public PluginState? State { get; init; }

    /// <summary>可用更新的版本；没有为 <see langword="null"/>。</summary>
    public string? UpdateAvailable { get; init; }

    /// <summary>源上存在但不兼容当前宿主版本的更高版本提示；没有为 <see langword="null"/>。</summary>
    public PluginIncompatibleUpdateInfo? IncompatibleUpdate { get; init; }

    /// <summary>观察期（更新后的一段时间，出错自动回滚）。</summary>
    public PluginUpdateObservation? Observation { get; init; }

    /// <summary>依赖它的已启用插件。</summary>
    public IReadOnlyList<string> Dependents { get; init; } = [];

    /// <summary>能回滚到的上一版本。</summary>
    public string? RollbackTarget { get; init; }

    /// <summary>已安装包覆盖了随附版本且允许恢复随附版本。</summary>
    public bool CanRestoreBundled { get; init; }

    /// <summary>随附版本号（用于按钮文案）。</summary>
    public string? BundledVersion { get; init; }

    /// <summary>历史上传/无源安装包可认领的推荐命名源名称；无需认领为 <see langword="null"/>。</summary>
    public string? ClaimSourceTarget { get; init; }

    /// <summary>经安全清洗的主页链接；不合法或未声明为 <see langword="null"/>。</summary>
    public string? SafeHomepage { get; init; }

    /// <summary>它声明的设置页地址。</summary>
    public string? SettingsUrl { get; init; }

    /// <summary>版本号文字。</summary>
    public string Version => Plugin.Version.ToString();

    /// <summary>内置模块。</summary>
    public bool IsBuiltIn => Plugin.Origin == PluginOrigin.BuiltIn;

    /// <summary>开发目录里的。</summary>
    public bool IsDevelopment => Plugin.Origin == PluginOrigin.Development;

    /// <summary>已安装的包。</summary>
    public bool IsInstalled => Plugin.Origin == PluginOrigin.Installed;

    /// <summary>被熔断暂停。</summary>
    public bool Suspended => !Enabled && State?.IsSuspended == true;
}

/// <summary>状态标签页。</summary>
/// <param name="Key">筛选键；全部为 <see langword="null"/>。</param>
/// <param name="Label">文字。</param>
/// <param name="Count">条数。</param>
/// <param name="Url">地址。</param>
/// <param name="IsCurrent">当前。</param>
/// <param name="Alert">用警示色调显示计数。</param>
public sealed record PluginListTab(string? Key, string Label, int Count, string Url, bool IsCurrent, bool Alert);

/// <summary>插件列表页（35 P19）的数据。</summary>
public sealed record PluginListModel
{
    /// <summary>当前地址状态。</summary>
    public required ListQuery Query { get; init; }

    /// <summary>标签页。</summary>
    public required IReadOnlyList<PluginListTab> Tabs { get; init; }

    /// <summary>筛选后的行。</summary>
    public required IReadOnlyList<PluginListRow> Rows { get; init; }

    /// <summary>目录里没能加载的条目。</summary>
    public required IReadOnlyList<PluginDiscoveryProblem> Problems { get; init; }

    /// <summary>上次检查更新的时间；没查过为 <see langword="null"/>。</summary>
    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>不可变部署模式（不能装 / 卸 / 更新）。</summary>
    public bool Immutable { get; init; }

    /// <summary>站点描述版本。</summary>
    public long DescriptorVersion { get; init; }

    /// <summary>要停用但被依赖挡住的插件（<c>?disable=</c>）：ID 与依赖它的插件。</summary>
    public (string Id, string Name, IReadOnlyList<string> Dependents)? DisableBlocked { get; init; }

    /// <summary>要卸载的插件（<c>?uninstall=</c>）：ID 和名字。</summary>
    public (string Id, string Name)? Uninstall { get; init; }

    /// <summary>有筛选在生效。</summary>
    public bool IsFiltered => Query.Search is not null || Query.Text("filter") is not null;
}

/// <summary>组装插件列表页（35 P19）：按 ID 汇总目录、已启用版本、激活状态与更新信息，再按标签页与搜索筛选。请求作用域。</summary>
public sealed class PluginListService(
    IPluginCatalog catalog,
    IPluginStateStore states,
    IPluginUpdater updater,
    IPluginInstaller installer,
    IAdminSettingsRegistry settingsPages,
    IAdminPageRegistry modulePages,
    AdminContext admin,
    IOptions<PluginOptions> options,
    ShellChanges changes,
    AdminClock clock,
    IStringLocalizer translator)
{
    /// <summary>标签页的键。</summary>
    public static class Filters
    {
        /// <summary>已启用。</summary>
        public const string Enabled = "enabled";

        /// <summary>已停用。</summary>
        public const string Disabled = "disabled";

        /// <summary>内置。</summary>
        public const string BuiltIn = "builtin";

        /// <summary>已安装。</summary>
        public const string Installed = "installed";

        /// <summary>开发目录。</summary>
        public const string Development = "dev";

        /// <summary>有更新。</summary>
        public const string Updates = "updates";

        /// <summary>被暂停。</summary>
        public const string Suspended = "suspended";
    }

    /// <summary>组装。</summary>
    /// <param name="query">地址状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public async Task<PluginListModel> LoadAsync(ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await catalog.RefreshAsync(cancellationToken);
        var descriptor = await changes.EffectiveDescriptorAsync(cancellationToken);
        var enabledVersions = descriptor.Plugins.ToDictionary(static p => p.Id, static p => p.Version, StringComparer.Ordinal);
        var all = await states.LoadAsync(cancellationToken);
        var updates = updater.Available.ToDictionary(static u => u.Id, StringComparer.Ordinal);
        var incompatible = updater.Incompatible.ToDictionary(static u => u.Id, StringComparer.Ordinal);
        var observations = updater.Observations.Where(o => o.Until > clock.Now).ToDictionary(static o => o.Id, StringComparer.Ordinal);
        var installedByPlugin = installer.Installed()
            .GroupBy(static p => p.Id, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.OrderByDescending(static p => p.InstalledAt).ToList(), StringComparer.Ordinal);
        var effectiveSources = options.Value.ResolveEffectiveSources();
        var namedSources = effectiveSources.Select(static s => s.Name).ToHashSet(StringComparer.Ordinal);
        var defaultClaimSource = effectiveSources.FirstOrDefault(static s => s.IsMarketplace)?.Name
            ?? (effectiveSources.Count > 0 ? effectiveSources[0].Name : null);
        var capabilities = await admin.GetCapabilitiesAsync(cancellationToken);
        var settingsByPlugin = PluginSettingsLinks.Resolve(settingsPages, modulePages, capabilities);
        var immutable = !options.Value.AllowRuntimeInstall;

        var rows = new List<PluginListRow>();
        foreach (var id in catalog.Plugins.Select(static p => p.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var candidates = catalog.Find(id);
            if (candidates.Count == 0)
            {
                continue;
            }

            var enabled = enabledVersions.TryGetValue(id, out var enabledVersion);
            var plugin = (enabled ? candidates.FirstOrDefault(p => p.Version == enabledVersion) : null) ?? candidates[0];
            var state = all.GetValueOrDefault(id);
            var observation = enabled
                ? observations.GetValueOrDefault(id) ?? PersistentObservation(id, plugin.Version, state, clock.Now)
                : null;
            var suspended = state?.IsSuspended == true && !enabled;
            var previous = observation?.From ?? state?.PreviousVersion;
            var bundled = candidates.FirstOrDefault(static c => c.Origin == PluginOrigin.Bundled);
            var installedList = installedByPlugin.GetValueOrDefault(id);
            var activeInstalled = installedList?.FirstOrDefault(p => string.Equals(p.Version, plugin.Version.ToNormalizedString(), StringComparison.Ordinal))
                ?? (installedList is { Count: > 0 } ? installedList[0] : null);
            var canClaim = !immutable
                && plugin.Origin == PluginOrigin.Installed
                && defaultClaimSource is not null
                && activeInstalled is not null
                && !namedSources.Contains(activeInstalled.Source);
            rows.Add(new PluginListRow
            {
                Plugin = plugin,
                Enabled = enabled,
                OriginLabel = plugin.Origin switch
                {
                    PluginOrigin.BuiltIn => translator["PluginList.BuiltIn"].Value,
                    PluginOrigin.Development => translator["PluginDetailPage.DevelopmentDirectory"].Value,
                    PluginOrigin.Bundled => translator["PluginList.Bundled"].Value,
                    _ => translator["Plugins.InstalledStatus"].Value,
                },
                Status = Status(enabled, suspended, state, observation),
                State = state,
                UpdateAvailable = enabled && updates.TryGetValue(id, out var update) ? update.Latest.ToNormalizedString() : null,
                IncompatibleUpdate = enabled && incompatible.TryGetValue(id, out var inc) ? inc : null,
                Observation = observation,
                Dependents = enabled ? PluginDependents.Of(catalog, descriptor, id) : [],
                RollbackTarget = enabled && previous is not null && previous != plugin.Version && candidates.Any(p => p.Version == previous) ? previous.ToNormalizedString() : null,
                CanRestoreBundled = !immutable && bundled is not null && installedList is { Count: > 0 },
                BundledVersion = bundled?.Version.ToNormalizedString(),
                ClaimSourceTarget = canClaim ? defaultClaimSource : null,
                SafeHomepage = PluginInstallService.SafeExternalUrl(plugin.Manifest.Homepage),
                SettingsUrl = enabled ? settingsByPlugin.GetValueOrDefault(id) : null,
            });
        }

        var filter = query.Text("filter");
        var plugins = rows.FindAll(static row => !row.IsBuiltIn);
        var tabs = new List<PluginListTab>
        {
            Tab(null, translator["PatternsPanel.All"].Value, plugins.Count, query, filter, alert: false),
            Tab(Filters.Enabled, translator["PluginDetailPage.Active"].Value, plugins.Count(static r => r.Enabled), query, filter, alert: false),
            Tab(Filters.Disabled, translator["PluginList.Inactive"].Value, plugins.Count(static r => !r.Enabled), query, filter, alert: false),
            Tab(Filters.BuiltIn, translator["PluginList.BuiltIn"].Value, rows.Count - plugins.Count, query, filter, alert: false),
            Tab(Filters.Installed, translator["Plugins.InstalledStatus"].Value, plugins.Count(static r => r.IsInstalled), query, filter, alert: false),
            Tab(Filters.Development, translator["PluginDetailPage.DevelopmentDirectory"].Value, plugins.Count(static r => r.IsDevelopment), query, filter, alert: false),
            Tab(Filters.Updates, translator["PluginList.UpdateAvailable"].Value, plugins.Count(static r => r.UpdateAvailable is not null), query, filter, alert: false),
            Tab(Filters.Suspended, translator["PluginList.Paused"].Value, plugins.Count(static r => r.Suspended), query, filter, alert: true),
        };

        IEnumerable<PluginListRow> shown = filter switch
        {
            Filters.Enabled => plugins.Where(static r => r.Enabled),
            Filters.Disabled => plugins.Where(static r => !r.Enabled),
            Filters.BuiltIn => rows.Where(static r => r.IsBuiltIn),
            Filters.Installed => plugins.Where(static r => r.IsInstalled),
            Filters.Development => plugins.Where(static r => r.IsDevelopment),
            Filters.Updates => plugins.Where(static r => r.UpdateAvailable is not null),
            Filters.Suspended => plugins.Where(static r => r.Suspended),
            _ => plugins,
        };
        if (query.Search is { } search)
        {
            shown = shown.Where(r => r.Plugin.Id.Contains(search, StringComparison.OrdinalIgnoreCase)
                || r.Plugin.Manifest.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || (r.Plugin.Manifest.Description?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        (string, string, IReadOnlyList<string>)? disableBlocked = null;
        if (query.Text("disable") is { } blockedId && rows.FirstOrDefault(r => r.Plugin.Id == blockedId && r.Enabled) is { } blockedRow && blockedRow.Dependents.Count > 0)
        {
            disableBlocked = (blockedId, blockedRow.Plugin.Manifest.Name, blockedRow.Dependents);
        }

        (string, string)? uninstall = null;
        if (!immutable && query.Text("uninstall") is { } uninstallId && rows.FirstOrDefault(r => r.Plugin.Id == uninstallId && r.IsInstalled && !r.Enabled) is { } target)
        {
            uninstall = (uninstallId, target.Plugin.Manifest.Name);
        }

        return new PluginListModel
        {
            Query = query,
            Tabs = tabs,
            Rows = [.. shown],
            Problems = catalog.Problems,
            CheckedAt = updater.LastCheckedAt ?? (updater.Available.Count > 0 ? updater.Available.Max(static u => u.CheckedAt) : null),
            Immutable = immutable,
            DescriptorVersion = descriptor.Version,
            DisableBlocked = disableBlocked,
            Uninstall = uninstall,
        };
    }

    private static PluginUpdateObservation? PersistentObservation(string id, NuGet.Versioning.SemanticVersion runningVersion, PluginState? state, DateTimeOffset now) =>
        state is { ObservationFrom: { } from, ObservationTo: { } to, ObservationUntil: { } until }
        && to == runningVersion
        && until > now
            ? new PluginUpdateObservation(id, from, to, until)
            : null;

    private (string Label, NpTone Tone, string? Title) Status(bool enabled, bool suspended, PluginState? state, PluginUpdateObservation? observation)
    {
        if (suspended)
        {
            var reason = state?.SuspendedReason;
            return (translator["PluginDetailPage.Paused"].Value, NpTone.Danger, reason is { Length: > 0 } ? $"{reason} · {clock.Brief(state!.SuspendedAt ?? clock.Now)}" : null);
        }

        if (observation is not null)
        {
            return (translator["DiagnosticsPage.InObservationPeriod"].Value, NpTone.Info, translator["PluginList.ToRollsBackAutomaticallyOnError", clock.Local(observation.Until).ToString("HH:mm", CultureInfo.InvariantCulture)].Value);
        }

        if (enabled)
        {
            return (translator["PluginDetailPage.Active"].Value, NpTone.Success, null);
        }

        return (translator["PluginList.Inactive"].Value, NpTone.Neutral, null);
    }

    private static PluginListTab Tab(string? key, string label, int count, ListQuery query, string? current, bool alert) =>
        new(key, label, count, query.With("filter", key), current == key, alert && count > 0);
}
