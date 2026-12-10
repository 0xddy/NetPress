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
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 主题页（35 P16）与安装主题页的表单动作：<c>POST /admin/_actions/themes</c>，整组要 <c>site:themes</c>，做完写闪存、302 回 <c>returnUrl</c>。
/// <c>action</c>：<c>activate:{id}</c>（长操作，经 <see cref="ShellChanges"/> 切换主题，重建站点运行时；主题要求没满足时回到列表并带 <c>?unmet={id}</c> 列出缺的）、
/// <c>preview:{id}</c>（开始预览：1 小时签名 cookie，只对本人生效；另外写一个明文 cookie 当倒计时提示，不参与授权判定）、
/// <c>stop-preview</c>（结束预览，两个 cookie 一起清）；第 5 周的主题包（<see cref="ThemeInstallService"/>）：
/// <c>delete:{id}</c>（<c>deleteData=1</c> 连数据一起删）、<c>update:{id}</c>（从源更新到最新版）、
/// <c>install</c>（multipart 的 <c>themezip</c> 上传）或 <c>install:{packageId}</c>（从主题源装，可带 <c>version</c>、<c>source</c>）、
/// <c>replace:{pendingId}</c>（「使用上传的版本替换已安装版本」）、<c>discard:{pendingId}</c>（「取消并返回」）。
/// 带 <c>ajax=1</c> 时不写闪存、不跳转，回 JSON（<see cref="ThemeActionResponse"/>，照 WordPress <c>wp_ajax_delete_theme / update_theme</c>）：
/// 主题页的「删除」「立即更新」由脚本就地完成；没有脚本时同一张表单照常提交。请求体上限按包大小上限放开（<see cref="PackageUploadLimit"/>）。
/// </summary>
public static class ThemeActionEndpoints
{
    /// <summary>主题动作的地址。</summary>
    public const string ThemesPath = "/admin/_actions/themes";

    /// <summary>主题列表的地址（动作做完回这里）。</summary>
    public const string ListPath = "/admin/themes";

    /// <summary>安装主题页的地址。</summary>
    public const string AddPath = "/admin/themes/add";

    /// <summary>
    /// 预览到期时间的展示提示 cookie：明文（只存一个 Unix 时间戳），只给浮条算「剩余 n 分钟」用；
    /// 真正的预览判定始终是 <see cref="IThemePreview"/> 自己的签名 cookie，这个提示被改写或丢失最多显示错倒计时，不影响安全。
    /// </summary>
    public const string PreviewHintCookie = "np_theme_preview_hint";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(ThemesPath, ThemesAsync)
            .DisableAntiforgery()
            .ExcludeFromDescription()
            .WithMetadata(PackageUploadLimit.For(endpoints.ServiceProvider.GetService<IOptions<PluginOptions>>()?.Value));
    }

    private static async Task ThemesAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IThemeCatalog themes,
        IThemePreview preview,
        ShellChanges changes,
        ICapabilityChecker checker,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (await AdminFormGuard.ReadFormAsync(
                http,
                antiforgery,
                ListPath,
                cancellationToken,
                onExpired: submission => FailAsync(http, submission.Ajax, submission.ReturnUrl, translator["AdminAction.TheFormHasExpiredPleaseTryAgain"].Value, StatusCodes.Status400BadRequest, cancellationToken)) is not { } submission)
        {
            return;
        }

        var (form, returnUrl, ajax) = submission;
        var requested = AdminPaths.Local(form["returnUrl"].ToString());

        if (!await checker.HasAsync(http.User, Capabilities.SiteThemes, cancellationToken))
        {
            await FailAsync(http, ajax, returnUrl, translator["ThemeAction.YouDoNotHavePermissionToManageThemes"].Value, StatusCodes.Status403Forbidden, cancellationToken);
            return;
        }

        var raw = form["action"].ToString();
        var colon = raw.IndexOf(':', StringComparison.Ordinal);
        var action = colon > 0 ? raw[..colon] : raw;
        var id = colon > 0 ? raw[(colon + 1)..].Trim() : "";

        switch (action)
        {
            case "stop-preview":
                preview.Stop(http);
                ClearHint(http);
                AdminFlash.Success(http.Response, translator["ThemeAction.PreviewEnded"].Value);
                break;

            case "preview":
                await StartPreviewAsync(http, id, themes, preview, translator, cancellationToken);
                break;

            case "activate":
                // 取消令牌不传给会改站点的操作：Shell 一旦开始重建就得做完。随主题一并启用插件要 site:plugins
                returnUrl = await ActivateAsync(http, id, themes, changes, returnUrl, await checker.HasAsync(http.User, Capabilities.SitePlugins, cancellationToken), translator);
                break;

            case "delete" when id.Length > 0:
            {
                var (replied, deleted) = await DeleteAsync(http, ajax, id, Checked(form["deleteData"]), themes, translator, cancellationToken);
                if (replied)
                {
                    return;
                }

                // 删掉了就回列表（浮层的 ?theme= 指着的主题已经没了）；没删掉留在原处
                if (deleted)
                {
                    returnUrl = ListQuery.Parse(returnUrl).With("theme", null, resetPage: false);
                }

                break;
            }

            case "update" when id.Length > 0:
                if (await UpdateAsync(http, ajax, id, themes, translator, cancellationToken))
                {
                    return;
                }

                break;

            case "install":
            case "replace" when id.Length > 0:
                if (await InstallAsync(http, ajax, action, id, form, translator, cancellationToken))
                {
                    return;
                }

                // 没装上：回提交的那一页（「损坏的主题」表里的「安装父主题」回列表），没给就回安装页
                returnUrl = requested ?? AddPath;
                break;

            case "discard" when id.Length > 0:
            {
                var install = http.RequestServices.GetRequiredService<ThemeInstallService>();
                var discarded = await install.DiscardAsync(id);
                if (ajax)
                {
                    await ReplyAsync(http, new ThemeActionResponse(discarded, discarded ? translator["ThemeAction.Cancelled"].Value : null, discarded ? null : translator["ThemeInstallPage.TheOriginalUploadedFileHasExpiredPleaseGoBackAnd"].Value), cancellationToken);
                    return;
                }

                // WordPress：删掉暂存的附件后 302 到 theme-install.php
                returnUrl = requested ?? AddPath;
                break;
            }

            default:
                await FailAsync(http, ajax, returnUrl, translator["AccountAction.UnrecognizedAction"].Value, StatusCodes.Status400BadRequest, cancellationToken);
                return;
        }

        http.Response.Redirect(returnUrl);
    }

    private static async Task StartPreviewAsync(HttpContext http, string id, IThemeCatalog themes, IThemePreview preview, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            LongOperationHeaders.MarkNormal(http.Response);
            AdminFlash.Error(http.Response, translator["ThemeAction.TheThemeDoesNotExist", id].Value);
            return;
        }

        try
        {
            var expiresAt = await preview.StartAsync(http, id, cancellationToken);
            if (http.Items.TryGetValue(ShellHost.PreviewBuiltOrAwaitedItemKey, out var flag) && flag is false)
            {
                LongOperationHeaders.MarkNormal(http.Response);
            }
            else
            {
                LongOperationHeaders.Mark(http.Response);
            }

            http.Response.Cookies.Append(PreviewHintCookie, expiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), new CookieOptions
            {
                Path = "/",
                HttpOnly = true,
                Secure = http.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Expires = expiresAt,
                IsEssential = true,
            });
            AdminFlash.Success(http.Response, translator["ThemeAction.PreviewStartedClickOpenTheSiteInANewTab"].Value);
        }
        catch (KeyNotFoundException)
        {
            LongOperationHeaders.MarkNormal(http.Response);
            AdminFlash.Error(http.Response, translator["ThemeAction.TheThemeDoesNotExist", id].Value);
        }
        catch (InvalidOperationException ex)
        {
            if (ex.InnerException is ShellBuildException)
            {
                LongOperationHeaders.Mark(http.Response);
            }
            else
            {
                LongOperationHeaders.MarkNormal(http.Response);
            }

            AdminFlash.Error(http.Response, translator["ThemeAction.CannotPreview", ex.Message].Value);
        }
    }

    /// <summary>
    /// 启用；返回做完回哪（主题要求没满足时回主题列表带 <c>?unmet={id}</c>，由页面列出缺的父主题、NetPress 版本与必需插件）。
    /// 没有 <c>site:plugins</c>（<paramref name="enablePlugins"/> 为假）时主题要的插件没启用也算没满足，不替他启用。
    /// </summary>
    private static async Task<string> ActivateAsync(HttpContext http, string id, IThemeCatalog themes, ShellChanges changes, string returnUrl, bool enablePlugins, IStringLocalizer translator)
    {
        var manifest = themes.Find(id);
        if (manifest is null)
        {
            LongOperationHeaders.MarkNormal(http.Response);
            AdminFlash.Error(http.Response, translator["ThemeAction.TheThemeDoesNotExist", id].Value);
            return returnUrl;
        }

        var result = await changes.ActivateThemeAsync(id, enablePlugins, CancellationToken.None);
        if (result.Kind is ShellChangeKind.Applied or ShellChangeKind.BuildFailed or ShellChangeKind.Conflict)
        {
            LongOperationHeaders.Mark(http.Response);
        }
        else
        {
            LongOperationHeaders.MarkNormal(http.Response);
        }
        if (result.Kind == ShellChangeKind.Unmet)
        {
            var back = ListQuery.Parse(returnUrl);
            if (string.Equals(back.Path, ListPath, StringComparison.OrdinalIgnoreCase))
            {
                return back.With("unmet", id, resetPage: false);
            }

            AdminFlash.Error(http.Response, result.Message ?? translator["ThemeAction.TheChangeWasNotApplied"].Value);
            return returnUrl;
        }

        var text = ShellChangeFlash.Describe(translator, result);
        if (result.Kind == ShellChangeKind.Applied)
        {
            // 主题要的插件装着而没启用的随主题一并启用：成功提示里点出来
            text = translator["ThemeAction.SwitchedTo", manifest.Name, text].Value + (result.AutoEnabled.Count > 0 ? result.Message : "");
        }

        AdminFlash.Set(http.Response, ShellChangeFlash.Tone(result), text);
        return returnUrl;
    }

    /// <summary>删除；返回是否已经回了 JSON、是否删掉了。</summary>
    private static async Task<(bool Replied, bool Deleted)> DeleteAsync(HttpContext http, bool ajax, string id, bool deleteData, IThemeCatalog themes, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var install = http.RequestServices.GetRequiredService<ThemeInstallService>();
        var name = NameOf(themes, id);
        var result = await install.DeleteAsync(id, deleteData);
        if (!result.Succeeded && result.Code is "immutable" or "install-directory" or "bundled" or "other-versions-installed" or "not-installed" or "active" or "parent-of-active")
        {
            LongOperationHeaders.MarkNormal(http.Response);
        }
        else
        {
            LongOperationHeaders.Mark(http.Response);
        }

        var failure = result.Succeeded ? null : ThemeInstallService.DeleteFailure(translator, result);
        if (ajax)
        {
            await ReplyAsync(http, failure is null
                ? new ThemeActionResponse(true, translator["Themes.TheThemeHasBeenDeleted"].Value) { Theme = id, ThemeName = name }
                : new ThemeActionResponse(false, Error: failure) { Theme = id, ThemeName = name, Code = result.Code }, cancellationToken);
            return (true, result.Succeeded);
        }

        if (failure is null)
        {
            AdminFlash.Success(http.Response, translator["Themes.TheThemeHasBeenDeleted"].Value);
        }
        else
        {
            AdminFlash.Error(http.Response, translator["Themes.DeleteFailed", failure].Value);
        }

        return (false, result.Succeeded);
    }

    /// <summary>从源更新；回了 JSON 返回 <see langword="true"/>。</summary>
    private static async Task<bool> UpdateAsync(HttpContext http, bool ajax, string id, IThemeCatalog themes, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var install = http.RequestServices.GetRequiredService<ThemeInstallService>();
        var before = themes.Find(id)?.Version;
        var hasConfiguredSource = http.RequestServices.GetRequiredService<IOptions<PluginOptions>>().Value.ResolveEffectiveSources().Count > 0;
        var result = await install.UpdateAsync(id);
        if (!result.Succeeded && result.Errors.Any(f =>
            f.Code is "runtime-install-disabled" or "install-directory" or "not-installed" or "no-source" or "not-newer"
            || (f.Code == "source" && !hasConfiguredSource)))
        {
            LongOperationHeaders.MarkNormal(http.Response);
        }
        else
        {
            LongOperationHeaders.Mark(http.Response);
        }

        var failure = ThemeInstallService.UpdateFailure(translator, result);
        var name = result.Uploaded?.Name ?? NameOf(themes, id);
        if (ajax)
        {
            await ReplyAsync(http, failure is null
                ? new ThemeActionResponse(true, result.Outcome == ThemeInstallOutcome.Downgraded ? translator["ThemeInstallPage.TheThemeWasDowngradedSuccessfully"].Value : translator["ThemeInstallPage.TheThemeWasUpgradedSuccessfully"].Value)
                {
                    Theme = id,
                    ThemeName = name,
                    OldVersion = result.Current?.Version ?? before,
                    NewVersion = result.Version?.ToNormalizedString(),
                    Outcome = Outcome(result.Outcome),
                }
                : new ThemeActionResponse(false, Error: failure) { Theme = id, ThemeName = name, Code = result.Errors.LastOrDefault()?.Code }, cancellationToken);
            return true;
        }

        if (failure is null)
        {
            AdminFlash.Success(http.Response, result.Outcome == ThemeInstallOutcome.Downgraded ? translator["ThemeInstallPage.TheThemeWasDowngradedSuccessfully"].Value : translator["ThemeInstallPage.TheThemeWasUpgradedSuccessfully"].Value);
        }
        else
        {
            AdminFlash.Error(http.Response, translator["Errors.UpdateFailedWithReason", failure].Value);
        }

        return false;
    }

    /// <summary>
    /// 上传安装（<c>install</c> + <c>themezip</c>）、从源装（<c>install:{packageId}</c>）、替换暂存（<c>replace:{pendingId}</c>）；已经回了响应（JSON 或跳回列表）返回 <see langword="true"/>。
    /// 安装页自己的表单直接渲染结果（update.php 那样）；走到这里的非 Ajax 提交只写闪存：装上了回列表，否则调用方回安装页。
    /// </summary>
    private static async Task<bool> InstallAsync(HttpContext http, bool ajax, string action, string id, IFormCollection form, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var install = http.RequestServices.GetRequiredService<ThemeInstallService>();
        var input = ThemeInstallInput.Read(form);
        ThemeInstallView view;
        if (action == "replace")
        {
            view = await install.ReplaceAsync(id, form["file"].ToString());
        }
        else if (id.Length > 0)
        {
            input.Id = id;
            view = await install.InstallFromSourceAsync(input, cancellationToken);
        }
        else
        {
            view = await install.UploadAsync(form.Files["themezip"], input, cancellationToken);
        }

        var requestedSource = action != "replace" && id.Length > 0 && input.Source.Trim() is { Length: > 0 } src ? src : null;
        var hasConfiguredSource = http.RequestServices.GetRequiredService<IOptions<PluginOptions>>().Value.ResolveEffectiveSources(requestedSource).Count > 0;
        if (view.Result is not null
            && (view.Result.Succeeded || !view.Result.Errors.Any(f =>
                f.Code is "runtime-install-disabled" or "install-directory" or "pending-expired"
                || (f.Code == "source" && !hasConfiguredSource))))
        {
            LongOperationHeaders.Mark(http.Response);
        }
        else
        {
            LongOperationHeaders.MarkNormal(http.Response);
        }

        var (succeeded, message, error) = Describe(view, translator);
        if (ajax)
        {
            if (view.Blocked)
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
            }

            await ReplyAsync(http, new ThemeActionResponse(succeeded, message, error)
            {
                Theme = view.ThemeId,
                ThemeName = view.ThemeName,
                OldVersion = view.Result?.Current?.Version,
                NewVersion = view.Result?.Version?.ToNormalizedString(),
                Outcome = view.Result is { } result ? Outcome(result.Outcome) : null,
                PendingId = view.Result?.PendingId,
                CanReplace = view.Exists ? view.Result!.CanReplace : null,
                Code = succeeded ? null : view.Errors is [.., var last] ? last.Code : view.Exists ? "exists" : null,
            }, cancellationToken, keepStatus: view.Blocked);
            return true;
        }

        if (succeeded)
        {
            AdminFlash.Success(http.Response, message!);
        }
        else
        {
            AdminFlash.Error(http.Response, error!);
        }

        // 装上了回列表，否则回安装页（同 WordPress 的「转到「主题安装器」页面」）
        if (succeeded)
        {
            http.Response.Redirect(ListPath);
            return true;
        }

        return false;
    }

    /// <summary>结果页的结论那一行（「主题安装成功。」「主题升级成功。」……；失败给第一条原因）。</summary>
    private static (bool Succeeded, string? Message, string? Error) Describe(ThemeInstallView view, IStringLocalizer translator)
    {
        if (view.Blocked)
        {
            return (false, null, translator["ThemeAction.SorryYouAreNotAllowedToInstallThemesOnThis"].Value);
        }

        if (view.Error is { } error)
        {
            return (false, null, error);
        }

        var result = view.Result!;
        if (result.Succeeded)
        {
            return (true, result.Outcome switch
            {
                ThemeInstallOutcome.Updated => translator["ThemeInstallPage.TheThemeWasUpgradedSuccessfully"].Value,
                ThemeInstallOutcome.Downgraded => translator["ThemeInstallPage.TheThemeWasDowngradedSuccessfully"].Value,
                _ => translator["ThemeInstallPage.TheThemeWasInstalledSuccessfully"].Value,
            }, null);
        }

        if (view.Exists)
        {
            return (false, null, translator["ThemeInstallPage.ThisThemeIsAlreadyInstalled"].Value);
        }

        return (false, null, view.Errors is [.., var finding] ? ThemeInstallService.Sentence(translator, finding.Message) : translator["ThemeInstallPage.TheThemeCouldNotBeInstalled"].Value);
    }

    private static string? Outcome(ThemeInstallOutcome outcome) => outcome.ToString().ToLowerInvariant();

    /// <summary>主题的显示名；目录里找不到就用 ID。</summary>
    private static string NameOf(IThemeCatalog themes, string id) => themes.Find(id)?.Name is { Length: > 0 } name ? name : id;

    /// <summary>出错：Ajax 回 JSON（带状态码），否则写闪存跳回去。</summary>
    private static Task FailAsync(HttpContext http, bool ajax, string returnUrl, string message, int status, CancellationToken cancellationToken)
    {
        if (ajax)
        {
            http.Response.StatusCode = status;
            return ReplyAsync(http, new ThemeActionResponse(false, Error: message), cancellationToken, keepStatus: true);
        }

        AdminFlash.Error(http.Response, message);
        http.Response.Redirect(returnUrl);
        return Task.CompletedTask;
    }

    private static Task ReplyAsync(HttpContext http, ThemeActionResponse body, CancellationToken cancellationToken, bool keepStatus = false)
    {
        if (!keepStatus)
        {
            http.Response.StatusCode = StatusCodes.Status200OK;
        }

        LongOperationHeaders.MarkNormalIfUnmarked(http.Response);
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.WriteAsJsonAsync(body, ThemeActionJsonContext.Default.ThemeActionResponse, cancellationToken: cancellationToken);
    }

    private static bool Checked(Microsoft.Extensions.Primitives.StringValues values) =>
        values.Count > 0 && values[^1] is not (null or "" or "0" or "false");

    private static void ClearHint(HttpContext http) => http.Response.Cookies.Delete(PreviewHintCookie, new CookieOptions { Path = "/" });
}

/// <summary>主题动作的 Ajax 响应（<c>ajax=1</c>）：照 WordPress <c>wp_send_json_success / error</c> 的字段。</summary>
/// <param name="Success">做成了。</param>
/// <param name="Message">做成时的一句话（读屏播报用）。</param>
/// <param name="Error">没做成的原因（脚本拼成「删除失败：%s」「更新失败：%s」）。</param>
public sealed record ThemeActionResponse(bool Success, string? Message = null, string? Error = null)
{
    /// <summary>主题 ID。</summary>
    public string? Theme { get; init; }

    /// <summary>主题的显示名。</summary>
    public string? ThemeName { get; init; }

    /// <summary>更新 / 替换前的版本。</summary>
    public string? OldVersion { get; init; }

    /// <summary>更新 / 安装后的版本。</summary>
    public string? NewVersion { get; init; }

    /// <summary>安装的结局：<c>installed</c>、<c>updated</c>、<c>downgraded</c>、<c>reinstalled</c>、<c>exists</c>、<c>failed</c>。</summary>
    public string? Outcome { get; init; }

    /// <summary>同 ID 已装时暂存的包（替换 / 丢掉用）。</summary>
    public string? PendingId { get; init; }

    /// <summary>同 ID 已装时能不能替换（为 false 时界面列原因、不给替换按钮）。</summary>
    public bool? CanReplace { get; init; }

    /// <summary>失败的机器码（安装器 / 删除的码）。</summary>
    public string? Code { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ThemeActionResponse))]
internal sealed partial class ThemeActionJsonContext : JsonSerializerContext;
