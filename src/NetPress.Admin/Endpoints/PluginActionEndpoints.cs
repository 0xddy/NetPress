using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NetPress.Admin.Services;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Shells;
using NetPress.Users;
using NuGet.Versioning;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 插件列表 / 详情 / 安装（35 P19–P21）的动作：都提交到 <c>POST /admin/_actions/plugins</c>，做完写闪存、302 回 <c>returnUrl</c>。
/// <c>action</c>：<c>enable:{id}</c>、<c>disable:{id}</c>（<c>withDependents=1</c> 一并停用依赖者；否则被挡住时回到列表并带 <c>?disable={id}</c> 弹确认）、
/// <c>update:{id}</c>（可带 <c>version</c>）、<c>rollback:{id}</c>、<c>resume:{id}</c>、<c>suspend:{id}</c>（<c>reason</c>）、<c>auto-update:{id}</c>（<c>enabled=1|0</c>）、
/// <c>uninstall:{id}</c>（<c>version</c> 可选、<c>deleteData=1</c>、<c>confirm=1</c>）、<c>install:{id}</c>（<c>version</c>、<c>source</c>、<c>enable</c>、<c>audit</c>、<c>force</c>）、
/// <c>check-updates</c>；批量的 <c>bulk-*</c> 见 <see cref="BulkAsync"/>。整组要 <c>site:plugins</c>。
/// 启停 / 更新 / 回滚 / 恢复会重建站点运行时（长操作，35 G4）：请求同步等到新 Shell 生效才返回。
/// 带 <c>ajax=1</c> 时不写闪存、不跳转，回 JSON（<see cref="PluginActionResponse"/>）：照 WordPress updates.js 的 Ajax 动作，
/// 插件列表的「现在更新」「删除」「自动更新」与安装页的「立即安装」由脚本就地完成；没有脚本时同一张表单照常提交。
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
        IPluginCatalog catalog,
        PluginInstallService install,
        AdminClock clock,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (await AdminFormGuard.ReadFormAsync(
                http,
                antiforgery,
                AdminPaths.Plugins,
                cancellationToken,
                onExpired: submission => FailAsync(http, submission.Ajax, submission.ReturnUrl, translator["AdminAction.TheFormHasExpiredPleaseTryAgain"].Value, StatusCodes.Status400BadRequest, cancellationToken)) is not { } submission)
        {
            return;
        }

        var (form, returnUrl, ajax) = submission;

        if (!await checker.HasAsync(http.User, Capabilities.SitePlugins, cancellationToken))
        {
            await FailAsync(http, ajax, returnUrl, translator["PluginAction.YouDoNotHavePermissionToManagePlugins"].Value, StatusCodes.Status403Forbidden, cancellationToken);
            return;
        }

        var raw = form["action"].ToString();
        var colon = raw.IndexOf(':', StringComparison.Ordinal);
        var action = colon > 0 ? raw[..colon] : raw;
        var id = colon > 0 ? raw[(colon + 1)..] : "";
        if (colon < 0 && action.StartsWith(BulkPrefix, StringComparison.Ordinal))
        {
            var ids = form["ids"].Where(static v => NetPress.Plugins.PluginId.IsValid(v?.Trim())).Select(static v => v!.Trim()).Distinct(StringComparer.Ordinal).ToArray();
            await BulkAsync(http, action[BulkPrefix.Length..], ids, changes, catalog, updater, installer, translator);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (action != "check-updates" && !NetPress.Plugins.PluginId.IsValid(id))
        {
            await FailAsync(http, ajax, returnUrl, translator["AccountAction.UnrecognizedAction"].Value, StatusCodes.Status400BadRequest, cancellationToken);
            return;
        }

        var name = NameOf(catalog, id);

        // 取消令牌不传给会改站点的操作：新 Shell 一旦开始切换就得做完
        switch (action)
        {
            case "enable":
            {
                var enableResult = await changes.EnablePluginAsync(id, CancellationToken.None);
                if (enableResult.Kind is ShellChangeKind.Applied or ShellChangeKind.BuildFailed or ShellChangeKind.Conflict)
                {
                    LongOperationHeaders.Mark(http.Response);
                }
                else
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                }

                Flash(http, enableResult);
                break;
            }

            case "disable":
            {
                var result = await changes.DisablePluginAsync(id, Checked(form["withDependents"]), CancellationToken.None);
                if (result.Kind is ShellChangeKind.Applied or ShellChangeKind.BuildFailed or ShellChangeKind.Conflict)
                {
                    LongOperationHeaders.Mark(http.Response);
                }
                else
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                }

                if (result.Kind == ShellChangeKind.Blocked && result.RequiredByTheme is null)
                {
                    http.Response.Redirect(ListQuery.Parse(returnUrl).With("disable", id, resetPage: false));
                    return;
                }

                // 当前主题链要它（RequiredByTheme）时没有「一并停用依赖者」可选：闪存直接说原因（先换主题再停用）
                Flash(http, result);
                break;
            }

            case "update":
            {
                SemanticVersion? requestedVersion = null;
                var version = form["version"].ToString().Trim();
                if (version.Length > 0 && !SemanticVersion.TryParse(version, out requestedVersion))
                {
                    await FailAsync(http, ajax, returnUrl, translator["PluginAction.InvalidVersionNumber", version].Value, StatusCodes.Status200OK, cancellationToken, new PluginActionResponse(false) { Plugin = id, PluginName = name });
                    return;
                }

                var result = await updater.UpdateAsync(id, version.Length > 0 ? version : null, CancellationToken.None);
                if (!result.Succeeded && (
                    result.Code is "immutable" or "not-ready" or "not-enabled" or "built-in" or "not-installed" or "install-directory" or "no-source"
                    || (requestedVersion is not null && result.Code is "same-version" or "not-newer" && result.To == requestedVersion)))
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                }
                else
                {
                    LongOperationHeaders.Mark(http.Response);
                }
                if (result.Succeeded)
                {
                    var observation = updater.Observations.FirstOrDefault(o => o.Id == id);
                    var until = observation is null ? null : clock.Local(observation.Until).ToString("HH:mm", CultureInfo.InvariantCulture);
                    var text = until is null ? translator["PluginAction.UpdatedTo", result.To?.ToString() ?? string.Empty].Value : translator["PluginAction.UpdatedToTheWatchPeriodRunsUntilAndErrorsWill", result.To?.ToString() ?? string.Empty, until].Value;
                    if (ajax)
                    {
                        await ReplyAsync(http, new PluginActionResponse(true, text)
                        {
                            Plugin = id,
                            PluginName = name,
                            OldVersion = result.From?.ToNormalizedString(),
                            NewVersion = result.To?.ToNormalizedString(),
                            ObservationUntil = until,
                        }, cancellationToken);
                        return;
                    }

                    AdminFlash.Success(http.Response, text);
                }
                else
                {
                    if (ajax)
                    {
                        await ReplyAsync(http, new PluginActionResponse(false, Error: result.Message ?? translator["PluginAction.TheUpdateDidNotGoThrough"].Value) { Plugin = id, PluginName = name }, cancellationToken);
                        return;
                    }

                    AdminFlash.Error(http.Response, result.Message ?? translator["PluginAction.TheUpdateDidNotGoThrough"].Value);
                }

                break;
            }

            case "rollback":
            {
                var result = await updater.RollbackAsync(id, CancellationToken.None);
                if (!result.Succeeded && result.Code is "not-ready" or "superseded" or "not-enabled" or "no-previous" or "same-version" or "not-installed")
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                }
                else
                {
                    LongOperationHeaders.Mark(http.Response);
                }

                Report(http, result.Succeeded, translator["PluginAction.RolledBackTo", result.To?.ToString() ?? string.Empty].Value, result.Message, translator);
                break;
            }

            case "restore-bundled":
            {
                var result = await updater.RestoreBundledAsync(id, CancellationToken.None);
                if (!result.Succeeded && result.Code is "immutable" or "not-ready" or "unsupported" or "no-bundled" or "not-overridden")
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                }
                else
                {
                    LongOperationHeaders.Mark(http.Response);
                }

                var successText = translator["PluginAction.RestoredBundledVersion", result.To?.ToNormalizedString() ?? string.Empty].Value;
                if (ajax)
                {
                    await ReplyAsync(http, result.Succeeded
                        ? new PluginActionResponse(true, successText) { Plugin = id, PluginName = name, OldVersion = result.From?.ToNormalizedString(), NewVersion = result.To?.ToNormalizedString() }
                        : new PluginActionResponse(false, Error: result.Message ?? translator["Comments.ThatDidNotWork"].Value) { Plugin = id, PluginName = name }, cancellationToken);
                    return;
                }

                Report(http, result.Succeeded, successText, result.Message, translator);
                break;
            }

            case "claim-source":
            {
                var source = form["source"].ToString().Trim();
                var result = await installer.ClaimSourceAsync(id, source, CancellationToken.None);
                if (!result.Succeeded && result.Code is "invalid-id" or "immutable" or "install-directory" or "source-not-found" or "not-installed")
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                }
                else
                {
                    LongOperationHeaders.Mark(http.Response);
                }

                var successText = translator["PluginAction.ClaimedPluginSource", result.Source ?? source].Value;
                if (ajax)
                {
                    await ReplyAsync(http, result.Succeeded
                        ? new PluginActionResponse(true, successText) { Plugin = id, PluginName = name }
                        : new PluginActionResponse(false, Error: result.Message ?? translator["Comments.ThatDidNotWork"].Value) { Plugin = id, PluginName = name }, cancellationToken);
                    return;
                }

                Report(http, result.Succeeded, successText, result.Message, translator);
                break;
            }

            case "resume":
            {
                var result = await breaker.ResumeAsync(id, CancellationToken.None);
                if ((!result.Succeeded && result.Code is "not-suspended" or "not-ready" or "not-installed")
                    || (result.Succeeded && result.Message is not null))
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                }
                else
                {
                    LongOperationHeaders.Mark(http.Response);
                }

                Report(http, result.Succeeded, translator["PluginAction.Restored"].Value, result.Message, translator);
                break;
            }

            case "suspend":
            {
                var reason = form["reason"].ToString().Trim();
                if (reason.Length == 0)
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                    AdminFlash.Error(http.Response, translator["PluginAction.WriteAShortReasonForTheDeactivation"].Value);
                    break;
                }

                var result = await breaker.SuspendAsync(id, reason, CancellationToken.None);
                if (!result.Succeeded && result.Code is "not-ready" or "not-enabled" or "built-in" or "auto-suspend-disabled")
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                }
                else
                {
                    LongOperationHeaders.Mark(http.Response);
                }

                Report(http, result.Succeeded, translator["PluginAction.DeactivatedAndFlagged"].Value, result.Message, translator);
                break;
            }

            case "auto-update":
            {
                var enabled = Checked(form["enabled"]);
                var set = await updater.SetAutoUpdateAsync(id, enabled, cancellationToken);
                if (ajax)
                {
                    await ReplyAsync(http, set
                        ? new PluginActionResponse(true, enabled ? translator["Plugins.AutoUpdatesEnabled"].Value : translator["Plugins.AutoUpdatesDisabled"].Value) { Plugin = id, PluginName = name, AutoUpdate = enabled }
                        : new PluginActionResponse(false, Error: translator["PluginAction.ItMustHaveBeenActivatedOnceBeforeAutomaticUpdatesCan"].Value) { Plugin = id, PluginName = name }, cancellationToken);
                    return;
                }

                if (set)
                {
                    AdminFlash.Success(http.Response, enabled ? translator["PluginAction.AutoUpdatesTurnedOn"].Value : translator["PluginAction.AutoUpdatesTurnedOff"].Value);
                }
                else
                {
                    AdminFlash.Error(http.Response, translator["PluginAction.ItMustHaveBeenActivatedOnceBeforeAutomaticUpdatesCan"].Value);
                }

                break;
            }

            case "uninstall":
            {
                string? failure = null;
                SemanticVersion? version = null;
                var versionText = form["version"].ToString().Trim();
                if (!Checked(form["confirm"]))
                {
                    failure = translator["PluginAction.PleaseCheckTheConfirmationBox"].Value;
                }
                else if (versionText.Length > 0 && versionText != "all" && !SemanticVersion.TryParse(versionText, out version))
                {
                    failure = translator["PluginAction.InvalidVersionNumber", versionText].Value;
                }

                if (failure is null)
                {
                    var result = await installer.UninstallAsync(id, version, Checked(form["deleteData"]), CancellationToken.None);
                    if (!result.Succeeded && result.Code is "immutable" or "install-directory" or "invalid-id" or "not-installed" or "enabled" or "other-versions-installed")
                    {
                        LongOperationHeaders.MarkNormal(http.Response);
                    }
                    else
                    {
                        LongOperationHeaders.Mark(http.Response);
                    }

                    failure = result.Succeeded ? null : result.Code == "enabled" ? translator["PluginAction.DeactivateItBeforeUninstalling"].Value : result.Message ?? translator["Comments.ThatDidNotWork"].Value;
                    if (result.Succeeded)
                    {
                        await http.RequestServices.GetRequiredService<AdminAuditTrail>().WriteAsync(PluginAudit.Uninstalled(id, name, version?.ToNormalizedString(), Checked(form["deleteData"])), CancellationToken.None);
                    }
                }

                if (ajax)
                {
                    await ReplyAsync(http, failure is null
                        ? new PluginActionResponse(true, translator["PluginAction.WasDeletedSuccessfully", name].Value) { Plugin = id, PluginName = name }
                        : new PluginActionResponse(false, Error: failure) { Plugin = id, PluginName = name }, cancellationToken);
                    return;
                }

                Report(http, failure is null, translator["PluginAction.Uninstalled"].Value, failure, translator);
                if (failure is null)
                {
                    returnUrl = ListQuery.Parse(returnUrl).With("uninstall", null, resetPage: false);
                }

                break;
            }

            case "install":
            {
                var input = PluginInstallService.Read(form);
                input.Id = id;
                var requestedSource = input.Source.Trim() is { Length: > 0 } src ? src : null;
                var hasConfiguredSource = http.RequestServices.GetRequiredService<IOptions<PluginOptions>>().Value.ResolveEffectiveSources(requestedSource).Count > 0;
                var outcome = await install.InstallFromSourceAsync(input, CancellationToken.None);
                if (outcome.Immutable || (!outcome.Succeeded && (
                    outcome.ErrorCode is "runtime-install-disabled" or "install-directory"
                    || (outcome.ErrorCode == "source" && !hasConfiguredSource))))
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                }
                else
                {
                    LongOperationHeaders.Mark(http.Response);
                }
                var installedName = NameOf(catalog, outcome.Id ?? id);
                var error = outcome.Succeeded ? null : outcome.Error ?? FirstError(outcome) ?? translator["PluginInstallPage.ThePackageWasNotInstalled"].Value;
                if (ajax)
                {
                    await ReplyAsync(http, outcome.Succeeded
                        ? new PluginActionResponse(true, translator["Plugininstall.TheInstallationCompletedSuccessfully"].Value) { Plugin = outcome.Id ?? id, PluginName = installedName, NewVersion = outcome.Version }
                        : new PluginActionResponse(false, Error: error) { Plugin = id, PluginName = installedName, CanForce = outcome.CanForce }, cancellationToken);
                    return;
                }

                Report(http, outcome.Succeeded, translator["PluginAction.Installed", installedName, (outcome.Version) ?? string.Empty].Value, error, translator);
                break;
            }

            case "check-updates":
            {
                LongOperationHeaders.Mark(http.Response);
                // 同 WordPress update-core.php 的「再次检查」：插件与主题一起查
                var found = (await updater.CheckAsync(cancellationToken)).Count;
                if (http.RequestServices.GetService<IThemeInstaller>() is { } themes)
                {
                    found += (await themes.CheckAsync(cancellationToken)).Count;
                }

                AdminFlash.Success(http.Response, found > 0 ? translator["PluginAction.FoundAvailableUpdates", found].Value : translator["PluginAction.EverythingIsUpToDate"].Value);
                break;
            }

            default:
                await FailAsync(http, ajax, returnUrl, translator["AccountAction.UnrecognizedAction"].Value, StatusCodes.Status400BadRequest, cancellationToken);
                return;
        }

        http.Response.Redirect(returnUrl);
    }

    /// <summary>插件的显示名（清单里的 name）；目录里找不到就用 ID。</summary>
    private static string NameOf(IPluginCatalog catalog, string id) =>
        id.Length == 0 ? id : catalog.Find(id) is { Count: > 0 } found ? found[0].Manifest.Name : id;

    private static string? FirstError(PluginInstallOutcome outcome) =>
        outcome.Findings.FirstOrDefault(static f => f.Severity == PluginAuditSeverity.Error)?.Message;

    /// <summary>出错：Ajax 回 JSON（带状态码），否则写闪存跳回去。</summary>
    private static Task FailAsync(HttpContext http, bool ajax, string returnUrl, string message, int status, CancellationToken cancellationToken, PluginActionResponse? body = null)
    {
        if (ajax)
        {
            http.Response.StatusCode = status;
            return ReplyAsync(http, (body ?? new PluginActionResponse(false)) with { Error = message }, cancellationToken, keepStatus: true);
        }

        AdminFlash.Error(http.Response, message);
        http.Response.Redirect(returnUrl);
        return Task.CompletedTask;
    }

    private static Task ReplyAsync(HttpContext http, PluginActionResponse body, CancellationToken cancellationToken, bool keepStatus = false)
    {
        if (!keepStatus)
        {
            http.Response.StatusCode = StatusCodes.Status200OK;
        }

        LongOperationHeaders.MarkNormalIfUnmarked(http.Response);
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.WriteAsJsonAsync(body, PluginActionJsonContext.Default.PluginActionResponse, cancellationToken: cancellationToken);
    }

    private static void Flash(HttpContext http, ShellChangeResult result) =>
        AdminFlash.Set(http.Response, ShellChangeFlash.Tone(result), ShellChangeFlash.Describe(http.RequestServices.GetRequiredService<IStringLocalizer>(), result));

    private static void Report(HttpContext http, bool succeeded, string success, string? failure, IStringLocalizer translator)
    {
        if (succeeded)
        {
            AdminFlash.Success(http.Response, success);
        }
        else
        {
            AdminFlash.Error(http.Response, failure ?? translator["Comments.ThatDidNotWork"].Value);
        }
    }

    /// <summary>
    /// 批量操作（插件列表的「批量操作」下拉，照 plugins.php）：<c>action=bulk-enable|bulk-disable|bulk-update|bulk-delete|bulk-auto-update-on|bulk-auto-update-off</c>，
    /// 勾选的插件 ID 在 <c>ids</c> 里。启用 / 停用合成一份新描述只重建一次 Shell（逐个调 <see cref="ShellChanges"/> 会拿着旧 Shell 的描述互相覆盖）；
    /// 停用时还有没勾上的已启用插件依赖它们就整批挡住。更新与删除是没有脚本时的退路：有脚本时页面照 WordPress 把勾选的逐个排进 Ajax 队列。
    /// </summary>
    private static async Task BulkAsync(HttpContext http, string bulk, string[] ids, ShellChanges changes, IPluginCatalog catalog, IPluginUpdater updater, IPluginInstaller installer, IStringLocalizer translator)
    {
        if (ids.Length == 0)
        {
            LongOperationHeaders.MarkNormal(http.Response);
            AdminFlash.Error(http.Response, translator["PluginAction.SelectThePluginsYouWantToActOnFirst"].Value);
            return;
        }

        switch (bulk)
        {
            case "enable":
            case "disable":
            {
                await catalog.RefreshAsync(CancellationToken.None);
                var descriptor = await changes.EffectiveDescriptorAsync(CancellationToken.None);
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
                    // 当前主题链要的插件不能停用（同单个停用的 ShellChanges.DisablePluginAsync）：先换主题
                    if (changes.BlockedByTheme(descriptor, ids) is { } required)
                    {
                        LongOperationHeaders.MarkNormal(http.Response);
                        AdminFlash.Error(http.Response, translator["PluginAction.NotDeactivated", (required.Message) ?? string.Empty].Value);
                        return;
                    }

                    var blocked = ids.SelectMany(pluginId => PluginDependents.Of(catalog, descriptor, pluginId)).Where(d => !ids.Contains(d, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
                    if (blocked.Count > 0)
                    {
                        LongOperationHeaders.MarkNormal(http.Response);
                        AdminFlash.Error(http.Response, translator["PluginAction.NotDeactivatedDependsOnTheSelectedPluginsSelectThemToo", string.Join(translator["InserterLibrary.Label"].Value, blocked)].Value);
                        return;
                    }

                    plugins.RemoveAll(p => ids.Contains(p.Id, StringComparer.Ordinal));
                }

                if (plugins.Count == descriptor.Plugins.Count && plugins.All(p => descriptor.Plugins.Contains(p)))
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                    AdminFlash.Success(http.Response, translator["PluginAction.NoChanges"].Value);
                    return;
                }

                var applyResult = await changes.ApplyAsync(descriptor with { Version = descriptor.Version + 1, Plugins = plugins }, CancellationToken.None);
                if (applyResult.Kind is ShellChangeKind.Applied or ShellChangeKind.BuildFailed or ShellChangeKind.Conflict)
                {
                    LongOperationHeaders.Mark(http.Response);
                }
                else
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                }

                Flash(http, applyResult);
                return;
            }

            case "update":
            {
                var didLongWork = false;
                var done = 0;
                var failed = new List<string>();
                foreach (var pluginId in ids)
                {
                    var result = await updater.UpdateAsync(pluginId, null, CancellationToken.None);
                    if (result.Succeeded || result.Code is not ("immutable" or "not-ready" or "not-enabled" or "built-in" or "not-installed" or "install-directory" or "no-source"))
                    {
                        didLongWork = true;
                    }

                    if (result.Succeeded)
                    {
                        done++;
                    }
                    else
                    {
                        failed.Add(translator["Announce.Label", NameOf(catalog, pluginId), (result.Message) ?? string.Empty].Value);
                    }
                }

                if (didLongWork)
                {
                    LongOperationHeaders.Mark(http.Response);
                }
                else
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                }

                AdminFlash.Set(
                    http.Response,
                    failed.Count == 0 ? "success" : "error",
                    BulkText(done, translator["PluginAction.PluginsUpdatedSuccessfully", done].Value, failed, translator["PluginAction.UpdatesFailed", failed.Count, string.Join(translator["Punctuation.Semicolon"].Value, failed)].Value));
                return;
            }

            case "delete":
            {
                var didLongWork = false;
                var done = 0;
                var failed = new List<string>();
                foreach (var pluginId in ids)
                {
                    var result = await installer.UninstallAsync(pluginId, null, deleteData: true, CancellationToken.None);
                    if (result.Succeeded || result.Code is not ("immutable" or "install-directory" or "invalid-id" or "not-installed" or "enabled" or "other-versions-installed"))
                    {
                        didLongWork = true;
                    }

                    if (result.Succeeded)
                    {
                        done++;
                        await http.RequestServices.GetRequiredService<AdminAuditTrail>().WriteAsync(PluginAudit.Uninstalled(pluginId, NameOf(catalog, pluginId), null, deleteData: true), CancellationToken.None);
                    }
                    else
                    {
                        failed.Add(translator["Announce.Label", NameOf(catalog, pluginId), (result.Code == "enabled" ? translator["PluginAction.DeactivateBeforeDeleting"].Value : result.Message) ?? string.Empty].Value);
                    }
                }

                if (didLongWork)
                {
                    LongOperationHeaders.Mark(http.Response);
                }
                else
                {
                    LongOperationHeaders.MarkNormal(http.Response);
                }

                AdminFlash.Set(
                    http.Response,
                    failed.Count == 0 ? "success" : "error",
                    BulkText(done, translator["PluginAction.PluginsDeleted", done].Value, failed, translator["PluginAction.WereNotDeleted", failed.Count, string.Join(translator["Punctuation.Semicolon"].Value, failed)].Value));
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

                var skipped = ids.Length - done;
                var text = (enabled ? translator["PluginAction.TurnedOnAutoUpdatesForPlugins", done].Value : translator["PluginAction.TurnedOffAutoUpdatesForPlugins", done].Value)
                    + (skipped > 0 ? translator["PluginAction.HaveNeverBeenActivatedSoThisCannotBeSet", skipped].Value : "");
                AdminFlash.Set(http.Response, done > 0 ? "success" : "error", text);
                return;
            }

            default:
                AdminFlash.Error(http.Response, translator["AccountAction.UnrecognizedAction"].Value);
                return;
        }
    }

    /// <summary>批量操作做完那一句：成功与失败各自是一条完整的句子，按条数拼起来。</summary>
    /// <param name="done">成功的条数。</param>
    /// <param name="doneText">成功那一句（已翻译）。</param>
    /// <param name="failed">失败的说明。</param>
    /// <param name="failedText">失败那一句（已翻译）。</param>
    /// <returns>提示文字。</returns>
    private static string BulkText(int done, string doneText, List<string> failed, string failedText) =>
        (done > 0 ? doneText : "") + (failed.Count > 0 ? failedText : "");

    private const string BulkPrefix = "bulk-";

    private static bool Checked(Microsoft.Extensions.Primitives.StringValues values) =>
        values.Count > 0 && values[^1] is not (null or "" or "0" or "false");
}

/// <summary>插件动作的 Ajax 响应（<c>ajax=1</c>）：照 WordPress <c>wp_send_json_success / error</c> 的字段。</summary>
/// <param name="Success">做成了。</param>
/// <param name="Message">做成时的一句话（读屏播报用）。</param>
/// <param name="Error">没做成的原因。</param>
public sealed record PluginActionResponse(bool Success, string? Message = null, string? Error = null)
{
    /// <summary>插件 ID。</summary>
    public string? Plugin { get; init; }

    /// <summary>插件的显示名。</summary>
    public string? PluginName { get; init; }

    /// <summary>更新前的版本。</summary>
    public string? OldVersion { get; init; }

    /// <summary>更新 / 安装后的版本。</summary>
    public string? NewVersion { get; init; }

    /// <summary>更新后观察期截止（站点时区 <c>HH:mm</c>）。</summary>
    public string? ObservationUntil { get; init; }

    /// <summary>自动更新现在是否开着。</summary>
    public bool? AutoUpdate { get; init; }

    /// <summary>安装失败但勾「强制安装」能越过。</summary>
    public bool? CanForce { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PluginActionResponse))]
internal sealed partial class PluginActionJsonContext : JsonSerializerContext;
