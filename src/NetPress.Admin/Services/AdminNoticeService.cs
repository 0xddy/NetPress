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
public sealed class AdminNoticeService(ShellHost shells, IPluginStateStore states, IPluginUpdater updater, IOptions<PluginOptions> pluginOptions, IHooks hooks, AdminContext admin, ITranslator translator)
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
                translator["站点运行在安全模式"],
                error.PluginId is null ? translator["构建在「{0}」步失败：{1}", error.Step, error.Message] : translator["插件「{0}」在「{1}」步失败：{2}", error.PluginId, error.Step, error.Message],
                Dismissible: false,
                Actions: [new AdminNoticeAction(translator["去诊断"], "/admin/diagnostics")]));
        }

        var diagnostics = shells.Diagnostics();
        if (diagnostics.RetiredAlive > 0)
        {
            notices.Add(new AdminNotice(
                "retired-alive",
                AdminNoticeTone.Info,
                translator["{0} 个旧的站点运行时还没回收", diagnostics.RetiredAlive],
                translator["建议在方便时重启以释放内存。"],
                Dismissible: true,
                Actions: [new AdminNoticeAction(translator["查看加载器"], "/admin/diagnostics")]));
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
                translator["插件「{0}」已被自动暂停", state.Id],
                state.SuspendedReason,
                Dismissible: false,
                Actions: [new AdminNoticeAction(translator["查看原因"], "/admin/plugins/" + Uri.EscapeDataString(state.Id)), new AdminNoticeAction(translator["恢复插件"], "/admin/plugins/" + Uri.EscapeDataString(state.Id) + "?action=resume")]));
        }

        if (!pluginOptions.Value.AllowRuntimeInstall)
        {
            notices.Add(new AdminNotice(
                "immutable",
                AdminNoticeTone.Info,
                translator["不可变部署模式"],
                translator["插件由部署流程预置，这里只能启停。"],
                Dismissible: true));
        }

        var updates = updater.Available;
        if (updates.Count > 0)
        {
            var names = string.Join(translator.TranslateContext("列表分隔符", "、"), updates.Take(3).Select(static u => $"{u.Id} {u.Latest}"));
            notices.Add(new AdminNotice(
                "updates",
                AdminNoticeTone.Info,
                translator["{0} 个插件有更新", updates.Count],
                updates.Count > 3 ? translator["{0} 等。", names] : translator["{0}。", names],
                Dismissible: true,
                Actions: [new AdminNoticeAction(translator["查看更新"], AdminPaths.PluginUpdates)]));
        }
    }
}
