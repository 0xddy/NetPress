using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Kernel.Shells;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 主题页（35 P16）的表单动作：<c>POST /admin/_actions/themes</c>，整组要 <c>site:themes</c>，做完写闪存、302 回 <c>returnUrl</c>。
/// <c>action</c>：<c>activate:{id}</c>（长操作，经 <see cref="ShellChanges"/> 切换主题，重建站点运行时）、
/// <c>preview:{id}</c>（开始预览：1 小时签名 cookie，只对本人生效；另外写一个明文 cookie 当倒计时提示，不参与授权判定）、
/// <c>stop-preview</c>（结束预览，两个 cookie 一起清）。
/// </summary>
public static class ThemeActionEndpoints
{
    /// <summary>主题动作的地址。</summary>
    public const string ThemesPath = "/admin/_actions/themes";

    /// <summary>主题列表的地址（动作做完回这里）。</summary>
    public const string ListPath = "/admin/themes";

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
        endpoints.MapPost(ThemesPath, ThemesAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task ThemesAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IThemeCatalog themes,
        IThemePreview preview,
        ShellChanges changes,
        ICapabilityChecker checker,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? ListPath;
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

        if (!await checker.HasAsync(http.User, Capabilities.SiteThemes, cancellationToken))
        {
            AdminFlash.Error(http.Response, "没有权限管理主题。");
            http.Response.Redirect(returnUrl);
            return;
        }

        var raw = form["action"].ToString();
        var colon = raw.IndexOf(':', StringComparison.Ordinal);
        var action = colon > 0 ? raw[..colon] : raw;
        var id = colon > 0 ? raw[(colon + 1)..] : "";

        switch (action)
        {
            case "stop-preview":
                preview.Stop(http);
                ClearHint(http);
                AdminFlash.Success(http.Response, "已结束预览。");
                break;

            case "preview":
                await StartPreviewAsync(http, id, themes, preview, cancellationToken);
                break;

            case "activate":
                // 取消令牌不传给会改站点的操作：Shell 一旦开始重建就得做完
                await ActivateAsync(http, id, themes, changes);
                break;

            default:
                AdminFlash.Error(http.Response, "不认识的操作。");
                break;
        }

        http.Response.Redirect(returnUrl);
    }

    private static async Task StartPreviewAsync(HttpContext http, string id, IThemeCatalog themes, IThemePreview preview, CancellationToken cancellationToken)
    {
        if (themes.Find(id) is null)
        {
            AdminFlash.Error(http.Response, $"主题 {id} 不存在。");
            return;
        }

        try
        {
            var expiresAt = await preview.StartAsync(http, id, cancellationToken);
            http.Response.Cookies.Append(PreviewHintCookie, expiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), new CookieOptions
            {
                Path = "/",
                HttpOnly = true,
                Secure = http.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Expires = expiresAt,
                IsEssential = true,
            });
            AdminFlash.Success(http.Response, "已开始预览；点「在新标签打开前台」看效果。");
        }
        catch (KeyNotFoundException)
        {
            AdminFlash.Error(http.Response, $"主题 {id} 不存在。");
        }
        catch (InvalidOperationException ex)
        {
            AdminFlash.Error(http.Response, $"无法预览：{ex.Message}。");
        }
    }

    private static async Task ActivateAsync(HttpContext http, string id, IThemeCatalog themes, ShellChanges changes)
    {
        var manifest = themes.Find(id);
        if (manifest is null)
        {
            AdminFlash.Error(http.Response, $"主题 {id} 不存在。");
            return;
        }

        var result = await changes.ActivateThemeAsync(id, CancellationToken.None);
        var text = ShellChangeFlash.Describe(result);
        AdminFlash.Set(http.Response, ShellChangeFlash.Tone(result), result.Kind == ShellChangeKind.Applied ? $"已切换到「{manifest.Name}」，{text}" : text);
    }

    private static void ClearHint(HttpContext http) => http.Response.Cookies.Delete(PreviewHintCookie, new CookieOptions { Path = "/" });
}
