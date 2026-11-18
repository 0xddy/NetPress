using System.Globalization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.UI;

namespace NetPress.Admin.Services;

/// <summary>插件列表的一行：一个目录条目（已安装的包装了几个版本就几行，只有描述里指定的那个版本算启用）。</summary>
public sealed record PluginListRow
{
    /// <summary>目录条目。</summary>
    public required PluginDescriptor Plugin { get; init; }

    /// <summary>已启用（这一版本在站点描述里）。</summary>
    public bool Enabled { get; init; }

    /// <summary>同一插件另有版本已启用，这一行是没启用的版本。</summary>
    public bool OtherVersion { get; init; }

    /// <summary>来源标签。</summary>
    public required string OriginLabel { get; init; }

    /// <summary>状态标签、色调、悬停说明。</summary>
    public required (string Label, NpTone Tone, string? Title) Status { get; init; }

    /// <summary>激活状态记录；没启用过为 <see langword="null"/>。</summary>
    public PluginState? State { get; init; }

    /// <summary>可用更新的版本；没有为 <see langword="null"/>。</summary>
    public string? UpdateAvailable { get; init; }

    /// <summary>观察期（更新后的一段时间，出错自动回滚）。</summary>
    public PluginUpdateObservation? Observation { get; init; }

    /// <summary>依赖它的已启用插件。</summary>
    public IReadOnlyList<string> Dependents { get; init; } = [];

    /// <summary>能回滚到的上一版本。</summary>
    public string? RollbackTarget { get; init; }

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
    public bool Suspended => State?.IsSuspended == true;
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

    /// <summary>要卸载的插件（<c>?uninstall=</c>）：ID、名字、已安装的版本、是否仍启用。</summary>
    public (string Id, string Name, IReadOnlyList<string> Versions, bool Enabled)? Uninstall { get; init; }

    /// <summary>有筛选在生效。</summary>
    public bool IsFiltered => Query.Search is not null || Query.Text("filter") is not null;
}

/// <summary>组装插件列表页（35 P19）：目录条目 + 站点描述（启用的版本）+ 激活状态（熔断、自动更新）+ 更新与观察期；按标签页与搜索筛选。请求作用域。</summary>
public sealed class PluginListService(
    IPluginCatalog catalog,
    IPluginStateStore states,
    IPluginUpdater updater,
    IPluginInstaller installer,
    IAdminSettingsRegistry settingsPages,
    IAdminPageRegistry modulePages,
    AdminContext admin,
    IOptions<PluginOptions> options,
    ShellBuildContext context,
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
        var descriptor = context.Descriptor;
        var enabledVersions = descriptor.Plugins.ToDictionary(static p => p.Id, static p => p.Version, StringComparer.Ordinal);
        var all = await states.LoadAsync(cancellationToken);
        var updates = updater.Available.ToDictionary(static u => u.Id, StringComparer.Ordinal);
        var observations = updater.Observations.Where(o => o.Until > clock.Now).ToDictionary(static o => o.Id, StringComparer.Ordinal);
        var capabilities = await admin.GetCapabilitiesAsync(cancellationToken);
        var settingsByPlugin = settingsPages.All.Where(page => capabilities.Contains(page.Capability))
            .GroupBy(static page => page.PluginId, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => AdminPaths.SettingsPage(group.First().Key), StringComparer.Ordinal);
        foreach (var group in modulePages.All.Where(page => page.IsPluginSettings && AdminContext.Satisfies(capabilities, page.Capabilities))
            .GroupBy(static page => page.PluginId, StringComparer.Ordinal))
        {
            settingsByPlugin[group.Key] = group.First().Url;
        }

        var rows = new List<PluginListRow>();
        foreach (var plugin in catalog.Plugins.OrderBy(static p => p.Id, StringComparer.Ordinal).ThenByDescending(static p => p.Version))
        {
            var state = all.GetValueOrDefault(plugin.Id);
            var enabled = enabledVersions.TryGetValue(plugin.Id, out var enabledVersion) && (plugin.Origin != PluginOrigin.Installed || enabledVersion == plugin.Version);
            var otherVersion = !enabled && plugin.Origin == PluginOrigin.Installed && enabledVersions.ContainsKey(plugin.Id);
            var observation = enabled ? observations.GetValueOrDefault(plugin.Id) : null;
            var suspended = state?.IsSuspended == true && !enabled;
            var status = Status(enabled, otherVersion, suspended, state, observation);
            rows.Add(new PluginListRow
            {
                Plugin = plugin,
                Enabled = enabled,
                OtherVersion = otherVersion,
                OriginLabel = plugin.Origin switch { PluginOrigin.BuiltIn => translator["PluginList.BuiltIn"].Value, PluginOrigin.Development => translator["PluginDetailPage.DevelopmentDirectory"].Value, _ => translator["Plugins.InstalledStatus"].Value },
                Status = status,
                State = state,
                UpdateAvailable = enabled && updates.TryGetValue(plugin.Id, out var update) ? update.Latest.ToNormalizedString() : null,
                Observation = observation,
                Dependents = enabled ? changes.DependentsOf(plugin.Id) : [],
                RollbackTarget = enabled && state?.PreviousVersion is { } previous ? previous.ToNormalizedString() : null,
                SettingsUrl = enabled ? settingsByPlugin.GetValueOrDefault(plugin.Id) : null,
            });
        }

        var filter = query.Text("filter");
        var tabs = new List<PluginListTab>
        {
            Tab(null, translator["PatternsPanel.All"].Value, rows.Count, query, filter, alert: false),
            Tab(Filters.Enabled, translator["PluginDetailPage.Active"].Value, rows.Count(static r => r.Enabled), query, filter, alert: false),
            Tab(Filters.Disabled, translator["PluginList.Inactive"].Value, rows.Count(static r => !r.Enabled && !r.OtherVersion), query, filter, alert: false),
            Tab(Filters.BuiltIn, translator["PluginList.BuiltIn"].Value, rows.Count(static r => r.IsBuiltIn), query, filter, alert: false),
            Tab(Filters.Installed, translator["Plugins.InstalledStatus"].Value, rows.Count(static r => r.IsInstalled), query, filter, alert: false),
            Tab(Filters.Development, translator["PluginDetailPage.DevelopmentDirectory"].Value, rows.Count(static r => r.IsDevelopment), query, filter, alert: false),
            Tab(Filters.Updates, translator["PluginList.UpdateAvailable"].Value, rows.Count(static r => r.UpdateAvailable is not null), query, filter, alert: false),
            Tab(Filters.Suspended, translator["PluginList.Paused"].Value, rows.Count(static r => r.Suspended), query, filter, alert: true),
        };

        IEnumerable<PluginListRow> shown = rows;
        shown = filter switch
        {
            Filters.Enabled => shown.Where(static r => r.Enabled),
            Filters.Disabled => shown.Where(static r => !r.Enabled && !r.OtherVersion),
            Filters.BuiltIn => shown.Where(static r => r.IsBuiltIn),
            Filters.Installed => shown.Where(static r => r.IsInstalled),
            Filters.Development => shown.Where(static r => r.IsDevelopment),
            Filters.Updates => shown.Where(static r => r.UpdateAvailable is not null),
            Filters.Suspended => shown.Where(static r => r.Suspended),
            _ => shown,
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

        (string, string, IReadOnlyList<string>, bool)? uninstall = null;
        if (query.Text("uninstall") is { } uninstallId && rows.FirstOrDefault(r => r.Plugin.Id == uninstallId) is { } target)
        {
            var versions = installer.Installed().Where(p => p.Id == uninstallId).Select(static p => p.Version.ToString()).Distinct(StringComparer.Ordinal).ToList();
            uninstall = (uninstallId, target.Plugin.Manifest.Name, versions, rows.Any(r => r.Plugin.Id == uninstallId && r.Enabled));
        }

        return new PluginListModel
        {
            Query = query,
            Tabs = tabs,
            Rows = [.. shown],
            Problems = catalog.Problems,
            CheckedAt = updater.Available.Count > 0 ? updater.Available.Max(static u => u.CheckedAt) : null,
            Immutable = !options.Value.AllowRuntimeInstall,
            DescriptorVersion = descriptor.Version,
            DisableBlocked = disableBlocked,
            Uninstall = uninstall,
        };
    }

    private (string Label, NpTone Tone, string? Title) Status(bool enabled, bool otherVersion, bool suspended, PluginState? state, PluginUpdateObservation? observation)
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

        return otherVersion ? (translator["PluginDetailPage.Inactive"].Value, NpTone.Neutral, null) : (translator["PluginList.Inactive"].Value, NpTone.Neutral, null);
    }

    private static PluginListTab Tab(string? key, string label, int count, ListQuery query, string? current, bool alert) =>
        new(key, label, count, query.With("filter", key), current == key, alert && count > 0);
}
