using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Shells;
using NetPress.Users;
using NuGet.Versioning;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 插件列表 / 详情（35 P19 / P21）的动作：都提交到 <c>POST /admin/_actions/plugins</c>，做完写闪存、302 回 <c>returnUrl</c>。
/// <c>action</c>：<c>enable:{id}</c>、<c>disable:{id}</c>（<c>withDependents=1</c> 一并停用依赖者；否则被挡住时回到列表并带 <c>?disable={id}</c> 弹确认）、
/// <c>update:{id}</c>（可带 <c>version</c>）、<c>rollback:{id}</c>、<c>resume:{id}</c>、<c>suspend:{id}</c>（<c>reason</c>）、<c>auto-update:{id}</c>（<c>enabled=1|0</c>）、
/// <c>uninstall:{id}</c>（<c>version</c> 可选、<c>deleteData=1</c>、<c>confirm=1</c>）、<c>check-updates</c>；批量的 <c>bulk-*</c> 见 <see cref="BulkAsync"/>。整组要 <c>site:plugins</c>。
/// 启停 / 更新 / 回滚 / 恢复会重建站点运行时（长操作，35 G4）：请求同步等到新 Shell 生效才返回。
/// </summary>
public static class PluginActionEndpoints
{
    /// <summary>插件动作的地址。</summary>
    public const string PluginsPath = "/admin/_actions/plugins";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(PluginsPath, PluginsAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task PluginsAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        ICapabilityChecker checker,
        ShellChanges changes,
        IPluginUpdater updater,
        IPluginInstaller installer,
        PluginCircuitBreaker breaker,
        ShellBuildContext context,
        IPluginCatalog catalog,
        AdminClock clock,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? AdminPaths.Plugins;
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            AdminFlash.Error(http.Response, "表单已过期，请重试。");
            http.Response.Redirect(returnUrl);
            return;
        }

        if (!await checker.HasAsync(http.User, Capabilities.SitePlugins, cancellationToken))
        {
            AdminFlash.Error(http.Response, "没有权限管理插件。");
            http.Response.Redirect(returnUrl);
            return;
        }

        var raw = form["action"].ToString();
        var colon = raw.IndexOf(':', StringComparison.Ordinal);
        var action = colon > 0 ? raw[..colon] : raw;
        var id = colon > 0 ? raw[(colon + 1)..] : "";
        if (colon < 0 && action.StartsWith(BulkPrefix, StringComparison.Ordinal))
        {
            await BulkAsync(http, action[BulkPrefix.Length..], [.. form["ids"].Where(static v => !string.IsNullOrWhiteSpace(v)).Select(static v => v!.Trim()).Distinct(StringComparer.Ordinal)], changes, context, catalog, updater);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (action != "check-updates" && string.IsNullOrWhiteSpace(id))
        {
            AdminFlash.Error(http.Response, "不认识的操作。");
            http.Response.Redirect(returnUrl);
            return;
        }

        // 取消令牌不传给会改站点的操作：新 Shell 一旦开始切换就得做完
        switch (action)
        {
            case "enable":
                Flash(http, await changes.EnablePluginAsync(id, CancellationToken.None));
                break;
            case "disable":
            {
                var result = await changes.DisablePluginAsync(id, Checked(form["withDependents"]), CancellationToken.None);
                if (result.Kind == ShellChangeKind.Blocked)
                {
                    http.Response.Redirect(ListQuery.Parse(returnUrl).With("disable", id, resetPage: false));
                    return;
                }

                Flash(http, result);
                break;
            }

            case "update":
            {
                var version = form["version"].ToString().Trim();
                if (version.Length > 0 && !SemanticVersion.TryParse(version, out _))
                {
                    AdminFlash.Error(http.Response, $"版本号不对：{version}。");
                    break;
                }

                var result = await updater.UpdateAsync(id, version.Length > 0 ? version : null, CancellationToken.None);
                if (result.Succeeded)
                {
                    var observation = updater.Observations.FirstOrDefault(o => o.Id == id);
                    AdminFlash.Success(http.Response, observation is null
                        ? $"已更新到 {result.To}。"
                        : $"已更新到 {result.To}；观察期至 {clock.Local(observation.Until).ToString("HH:mm", CultureInfo.InvariantCulture)}，出错会自动回滚。");
                }
                else
                {
                    AdminFlash.Error(http.Response, result.Message ?? "没有更新成。");
                }

                break;
            }

            case "rollback":
            {
                var result = await updater.RollbackAsync(id, CancellationToken.None);
                Report(http, result.Succeeded, $"已回滚到 {result.To}。", result.Message);
                break;
            }

            case "resume":
            {
                var result = await breaker.ResumeAsync(id, CancellationToken.None);
                Report(http, result.Succeeded, "已恢复。", result.Message);
                break;
            }

            case "suspend":
            {
                var reason = form["reason"].ToString().Trim();
                if (reason.Length == 0)
                {
                    AdminFlash.Error(http.Response, "写一句停用的原因。");
                    break;
                }

                var result = await breaker.SuspendAsync(id, reason, CancellationToken.None);
                Report(http, result.Succeeded, "已停用并标记。", result.Message);
                break;
            }

            case "auto-update":
            {
                var enabled = Checked(form["enabled"]);
                var set = await updater.SetAutoUpdateAsync(id, enabled, cancellationToken);
                if (set)
                {
                    AdminFlash.Success(http.Response, enabled ? "已开启自动更新。" : "已关闭自动更新。");
                }
                else
                {
                    AdminFlash.Error(http.Response, "启用过一次才能设自动更新。");
                }

                break;
            }

            case "uninstall":
            {
                if (!Checked(form["confirm"]))
                {
                    AdminFlash.Error(http.Response, "请勾选确认。");
                    break;
                }

                var versionText = form["version"].ToString().Trim();
                SemanticVersion? version = null;
                if (versionText.Length > 0 && versionText != "all" && !SemanticVersion.TryParse(versionText, out version))
                {
                    AdminFlash.Error(http.Response, $"版本号不对：{versionText}。");
                    break;
                }

                var result = await installer.UninstallAsync(id, version, Checked(form["deleteData"]), CancellationToken.None);
                Report(http, result.Succeeded, "已卸载。", result.Code == "enabled" ? "先停用再卸载。" : result.Message);
                returnUrl = ListQuery.Parse(returnUrl).With("uninstall", null, resetPage: false);
                break;
            }

            case "check-updates":
            {
                var found = await updater.CheckAsync(cancellationToken);
                AdminFlash.Success(http.Response, found.Count > 0 ? $"检查到 {found.Count} 个可用更新。" : "都是最新的。");
                break;
            }

            default:
                AdminFlash.Error(http.Response, "不认识的操作。");
                break;
        }

        http.Response.Redirect(returnUrl);
    }

    private static void Flash(HttpContext http, ShellChangeResult result) =>
        AdminFlash.Set(http.Response, ShellChangeFlash.Tone(result), ShellChangeFlash.Describe(result));

    private static void Report(HttpContext http, bool succeeded, string success, string? failure)
    {
        if (succeeded)
        {
            AdminFlash.Success(http.Response, success);
        }
        else
        {
            AdminFlash.Error(http.Response, failure ?? "没有做成。");
        }
    }

    /// <summary>
    /// 批量操作（插件列表的「批量操作」下拉，照 plugins.php）：<c>action=bulk-enable|bulk-disable|bulk-auto-update-on|bulk-auto-update-off</c>，勾选的插件 ID 在 <c>ids</c> 里。
    /// 启用 / 停用合成一份新描述只重建一次 Shell（逐个调 <see cref="ShellChanges"/> 会拿着旧 Shell 的描述互相覆盖）；
    /// 停用时还有没勾上的已启用插件依赖它们就整批挡住。
    /// </summary>
    private static async Task BulkAsync(HttpContext http, string bulk, IReadOnlyList<string> ids, ShellChanges changes, ShellBuildContext context, IPluginCatalog catalog, IPluginUpdater updater)
    {
        if (ids.Count == 0)
        {
            AdminFlash.Error(http.Response, "先勾选要处理的插件。");
            return;
        }

        switch (bulk)
        {
            case "enable":
            case "disable":
            {
                await catalog.RefreshAsync(CancellationToken.None);
                var descriptor = context.Descriptor;
                var plugins = descriptor.Plugins.ToList();
                if (bulk == "enable")
                {
                    foreach (var pluginId in ids.Where(i => !plugins.Any(p => p.Id == i)))
                    {
                        if (catalog.Find(pluginId) is { Count: > 0 } candidates)
                        {
                            plugins.Add(new PluginRef(pluginId, candidates[0].Version));
                        }
                    }
                }
                else
                {
                    var blocked = ids.SelectMany(changes.DependentsOf).Where(d => !ids.Contains(d, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
                    if (blocked.Count > 0)
                    {
                        AdminFlash.Error(http.Response, $"没有停用：{string.Join("、", blocked)} 依赖勾选的插件，一并勾上再停用。");
                        return;
                    }

                    plugins.RemoveAll(p => ids.Contains(p.Id, StringComparer.Ordinal));
                }

                if (plugins.Count == descriptor.Plugins.Count && plugins.All(p => descriptor.Plugins.Contains(p)))
                {
                    AdminFlash.Success(http.Response, "没有变化。");
                    return;
                }

                Flash(http, await changes.ApplyAsync(descriptor with { Version = descriptor.Version + 1, Plugins = plugins }, CancellationToken.None));
                return;
            }

            case "auto-update-on":
            case "auto-update-off":
            {
                var enabled = bulk == "auto-update-on";
                var done = 0;
                foreach (var pluginId in ids)
                {
                    if (await updater.SetAutoUpdateAsync(pluginId, enabled, CancellationToken.None))
                    {
                        done++;
                    }
                }

                var skipped = ids.Count - done;
                var text = "已为 " + done.ToString(CultureInfo.InvariantCulture) + (enabled ? " 个插件开启自动更新。" : " 个插件关闭自动更新。")
                    + (skipped > 0 ? $"{skipped} 个没有启用过，设不了。" : "");
                AdminFlash.Set(http.Response, done > 0 ? "success" : "error", text);
                return;
            }

            default:
                AdminFlash.Error(http.Response, "不认识的操作。");
                return;
        }
    }

    private const string BulkPrefix = "bulk-";

    private static bool Checked(Microsoft.Extensions.Primitives.StringValues values) =>
        values.Count > 0 && values[^1] is not (null or "" or "0" or "false");
}
