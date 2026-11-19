using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NetPress.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>
/// 站点级通知（35 G1「通知区」）：核心先放入安全模式、被熔断的插件、不可变部署、可用更新、未回收的旧 Shell，再经 <c>Admin.Notices</c> 钩子让插件追加。
/// 诊断类只给有 <c>site:diagnostics</c> 的人看，插件类只给有 <c>site:plugins</c> 的人看。按危险 → 警告 → 信息排序。请求作用域。
/// </summary>
public sealed class AdminNoticeService(ShellHost shells, IPluginStateStore states, IPluginUpdater updater, IOptions<PluginOptions> pluginOptions, IHooks hooks, AdminContext admin, IStringLocalizer translator)
{
    private IReadOnlyList<AdminNotice>? _notices;

    /// <summary>当前用户看到的通知（请求内只算一次）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>通知，已排序。</returns>
    public async ValueTask<IReadOnlyList<AdminNotice>> GetAsync(CancellationToken cancellationToken = default)
    {
        if (_notices is not null)
        {
            return _notices;
        }

        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        IList<AdminNotice> notices = [];
        if (owned.Contains(Capabilities.SiteDiagnostics))
        {
            AddShellNotices(notices);
        }

        if (owned.Contains(Capabilities.SitePlugins))
        {
            await AddPluginNoticesAsync(notices, cancellationToken);
        }

        if (hooks.HasHandlers(AdminHooks.Notices))
        {
            notices = await hooks.ApplyAsync(AdminHooks.Notices, notices, new AdminMenuArgs(admin.Principal, owned), cancellationToken);
        }

        _notices = [.. notices.OrderBy(static n => n.Tone switch { AdminNoticeTone.Danger => 0, AdminNoticeTone.Warning => 1, AdminNoticeTone.Success => 2, _ => 3 })];
        return _notices;
    }

    private void AddShellNotices(IList<AdminNotice> notices)
    {
        if (shells.SafeMode is { } safe)
        {
            var error = safe.Error;
            notices.Add(new AdminNotice(
                "safe-mode",
                AdminNoticeTone.Danger,
                translator["AdminNotice.TheSiteIsRunningInSafeMode"].Value,
                error.PluginId is null ? translator["AdminNotice.TheBuildFailedAtStep", error.Step, error.Message].Value : translator["AdminNotice.ThePluginFailedAtStep", error.PluginId, error.Step, error.Message].Value,
                Dismissible: false,
                Actions: [new AdminNoticeAction(translator["AdminNotice.GoToSiteHealth"].Value, "/admin/diagnostics")]));
        }

        var diagnostics = shells.Diagnostics();
        if (diagnostics.RetiredLingering > 0)
        {
            notices.Add(new AdminNotice(
                "retired-alive",
                AdminNoticeTone.Info,
                translator["AdminNotice.OldSiteRuntimesHaveNotBeenCollectedYet", diagnostics.RetiredLingering].Value,
                translator["AdminNotice.RestartingAtAConvenientTimeIsRecommendedToFreeMemory"].Value,
                Dismissible: true,
                Actions: [new AdminNoticeAction(translator["AdminNotice.ViewLoaders"].Value, "/admin/diagnostics")]));
        }
    }

    private async Task AddPluginNoticesAsync(IList<AdminNotice> notices, CancellationToken cancellationToken)
    {
        var all = await states.LoadAsync(cancellationToken);
        var suspended = all.Values.Where(static s => s.SuspendedAt is not null).OrderBy(static s => s.Id).ToList();
        foreach (var state in suspended)
        {
            notices.Add(new AdminNotice(
                "suspended:" + state.Id,
                AdminNoticeTone.Warning,
                translator["AdminNotice.ThePluginWasPausedAutomatically", state.Id].Value,
                state.SuspendedReason,
                Dismissible: false,
                Actions: [new AdminNoticeAction(translator["AdminNotice.ViewTheReason"].Value, "/admin/plugins/" + Uri.EscapeDataString(state.Id)), new AdminNoticeAction(translator["AdminNotice.RestorePlugin"].Value, "/admin/plugins/" + Uri.EscapeDataString(state.Id) + "?action=resume")]));
        }

        if (!pluginOptions.Value.AllowRuntimeInstall)
        {
            notices.Add(new AdminNotice(
                "immutable",
                AdminNoticeTone.Info,
                translator["AdminNotice.ImmutableDeploymentMode"].Value,
                translator["AdminNotice.PluginsAreProvisionedByTheDeploymentPipelineYouCanOnly"].Value,
                Dismissible: true));
        }

        var updates = updater.Available;
        if (updates.Count > 0)
        {
            var names = string.Join(translator.TranslateContext("列表分隔符", "AdminNotice.Label"), updates.Take(3).Select(static u => $"{u.Id} {u.Latest}"));
            notices.Add(new AdminNotice(
                "updates",
                AdminNoticeTone.Info,
                translator["AdminNotice.PluginsHaveUpdates", updates.Count].Value,
                updates.Count > 3 ? translator["AdminNotice.AndOthers", names].Value : translator["MediaAction.Label", names].Value,
                Dismissible: true,
                Actions: [new AdminNoticeAction(translator["AdminNotice.ViewUpdates"].Value, AdminPaths.PluginUpdates)]));
        }
    }
}
