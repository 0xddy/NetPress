using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Mail;
using NetPress.Rendering;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// 前台账户页面：<c>/account/login</c>（GET 渲染模板 <c>account-login</c>，POST 表单登录）、<c>/account/logout</c>（POST）、<c>/account/denied</c>、
/// <c>/account/lost-password</c> 与 <c>/account/reset-password</c>（找回密码，模板 <c>account-lost-password</c> / <c>account-reset-password</c>）。主题可整体覆盖模板。
/// 后台的登录页与找回密码页也提交到这里（<c>failureUrl</c> / <c>doneUrl</c> / <c>resetUrl</c> 这几个站内地址参数决定去向）。
/// </summary>
public static class AccountPages
{
    /// <summary>申请重置后固定回这一句：账号存不存在都一样，不暴露账号。</summary>
    public const string ResetRequested = "如果这个账号存在，重置链接已发到它的邮箱。";

    /// <summary>令牌不对、过期或链接缺参数。</summary>
    public const string LinkExpired = "这个链接已失效，重新申请一次。";

    /// <summary>缺省的重置页（表单没给 <c>resetUrl</c> 时）。</summary>
    private const string DefaultResetPath = "/account/reset-password";

    /// <summary>缺省的重置完成去向（表单没给 <c>doneUrl</c> 时）。</summary>
    private const string DefaultResetDonePath = "/account/login?reset=1";

    private const string FormExpired = "表单已过期，请重试";

    private const string PasswordMismatch = "两次输入的密码不一样。";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var account = endpoints.MapGroup("/account").WithTags("账户页面").ExcludeFromDescription();
        account.MapGet("/login", LoginPageAsync);
        account.MapPost("/login", LoginAsync).DisableAntiforgery();
        account.MapPost("/logout", LogoutAsync).DisableAntiforgery();
        account.MapGet("/denied", DeniedAsync);
        account.MapGet("/lost-password", LostPasswordPageAsync);
        account.MapPost("/lost-password", LostPasswordAsync).DisableAntiforgery();
        account.MapGet("/reset-password", ResetPasswordPageAsync);
        account.MapPost("/reset-password", ResetPasswordAsync).DisableAntiforgery();
    }

    private static Task LoginPageAsync(HttpContext http, IPageRenderer renderer, CancellationToken cancellationToken)
    {
        var returnUrl = LocalUrl(http.Request.Query["returnUrl"].ToString());
        if (http.User.Identity?.IsAuthenticated == true)
        {
            http.Response.Redirect(returnUrl ?? "/");
            return Task.CompletedTask;
        }

        // 刚改完密码回到这里（/account/reset-password 的缺省去向带 reset=1）
        var notice = http.Request.Query["reset"].Count > 0 ? "密码已重置，请登录。" : null;
        return renderer.RenderPageAsync(http, "account-login", Data(null, returnUrl, null, notice), StatusCodes.Status200OK, cancellationToken);
    }

    private static async Task LoginAsync(HttpContext http, IAntiforgery antiforgery, IUserDirectory users, IPageRenderer renderer, CancellationToken cancellationToken)
    {
        var form = await http.Request.ReadFormAsync(cancellationToken);
        var userName = form["userName"].ToString().Trim();
        var returnUrl = LocalUrl(form["returnUrl"].ToString());
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            await renderer.RenderPageAsync(http, "account-login", Data(FormExpired, returnUrl, userName), StatusCodes.Status400BadRequest, cancellationToken);
            return;
        }

        var user = string.IsNullOrEmpty(userName) ? null : await users.CheckPasswordAsync(userName, form["password"].ToString(), cancellationToken);
        if (user is null)
        {
            // 后台登录页（/admin/login）用同一个端点提交；失败回到它自己带着错误标记，而不是渲染前台模板
            if (LocalUrl(form["failureUrl"].ToString()) is { } failureUrl)
            {
                var separator = failureUrl.Contains('?') ? '&' : '?';
                http.Response.Redirect($"{failureUrl}{separator}error=1&userName={Uri.EscapeDataString(userName)}{(returnUrl is null ? "" : "&returnUrl=" + Uri.EscapeDataString(returnUrl))}");
                return;
            }

            await renderer.RenderPageAsync(http, "account-login", Data("登录名或密码不对，或账户已锁定", returnUrl, userName), StatusCodes.Status200OK, cancellationToken);
            return;
        }

        await UserEndpoints.SignInAsync(http, user, persistent: form["remember"].Count > 0);
        http.Response.Redirect(returnUrl ?? "/");
    }

    private static async Task LogoutAsync(HttpContext http, IAntiforgery antiforgery, CancellationToken cancellationToken)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsync(FormExpired, cancellationToken);
            return;
        }

        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var form = http.Request.HasFormContentType ? await http.Request.ReadFormAsync(cancellationToken) : null;
        http.Response.Redirect(LocalUrl(form?["returnUrl"].ToString()) ?? "/");
    }

    private static Task DeniedAsync(HttpContext http, IPageRenderer renderer, CancellationToken cancellationToken) =>
        renderer.RenderPageAsync(http, "account-denied", new Dictionary<string, object?>(StringComparer.Ordinal) { ["return_url"] = LocalUrl(http.Request.Query["returnUrl"].ToString()) }, StatusCodes.Status403Forbidden, cancellationToken);

    // ───────────── 找回密码 ─────────────

    private static Task LostPasswordPageAsync(HttpContext http, IPageRenderer renderer, CancellationToken cancellationToken) =>
        renderer.RenderPageAsync(
            http,
            "account-lost-password",
            LostPasswordData(http.Request.Query["sent"].Count > 0 ? ResetRequested : null, null, LocalUrl(http.Request.Query["resetUrl"].ToString())),
            StatusCodes.Status200OK,
            cancellationToken);

    /// <summary>
    /// 申请重置：账号存不存在都回 <see cref="ResetRequested"/>。存在且有邮箱、没被限速时签一个令牌、拼出
    /// <c>{site.Url}{resetUrl}?uid=…&amp;token=…</c> 发信。给了 <c>doneUrl</c>（后台页用）就 302 到它并带 <c>sent=1</c>。
    /// </summary>
    private static async Task LostPasswordAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IUserDirectory users,
        ISiteInfo site,
        PasswordResetThrottle throttle,
        IPageRenderer renderer,
        CancellationToken cancellationToken)
    {
        var form = await http.Request.ReadFormAsync(cancellationToken);
        var userName = form["userName"].ToString().Trim();
        var resetUrl = LocalUrl(form["resetUrl"].ToString()) ?? DefaultResetPath;
        var doneUrl = LocalUrl(form["doneUrl"].ToString());
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            await renderer.RenderPageAsync(http, "account-lost-password", LostPasswordData(null, userName, resetUrl, FormExpired), StatusCodes.Status400BadRequest, cancellationToken);
            return;
        }

        if (userName.Length > 0 && throttle.TryAddress(http.Connection.RemoteIpAddress))
        {
            await SendResetAsync(http, users, site, throttle, userName, resetUrl, cancellationToken);
        }

        if (doneUrl is not null)
        {
            http.Response.Redirect(doneUrl + (doneUrl.Contains('?') ? '&' : '?') + "sent=1");
            return;
        }

        await renderer.RenderPageAsync(http, "account-lost-password", LostPasswordData(ResetRequested, null, resetUrl), StatusCodes.Status200OK, cancellationToken);
    }

    private static async Task SendResetAsync(
        HttpContext http,
        IUserDirectory users,
        ISiteInfo site,
        PasswordResetThrottle throttle,
        string userName,
        string resetUrl,
        CancellationToken cancellationToken)
    {
        var user = userName.Contains('@', StringComparison.Ordinal)
            ? await users.FindByEmailAsync(userName, cancellationToken) ?? await users.FindByNameAsync(userName, cancellationToken)
            : await users.FindByNameAsync(userName, cancellationToken) ?? await users.FindByEmailAsync(userName, cancellationToken);
        if (user is null || string.IsNullOrWhiteSpace(user.Email))
        {
            return;
        }

        // 没装邮件子系统的宿主照常出页面，只是发不出去
        if (http.RequestServices.GetService<IMailer>() is not { } mailer || !throttle.TryAccount(user.Id))
        {
            return;
        }

        if (await users.CreatePasswordResetTokenAsync(user.Id, cancellationToken) is not { } token)
        {
            return;
        }

        var query = resetUrl.Contains('?') ? '&' : '?';
        var link = $"{site.Current.Absolute(resetUrl)}{query}uid={user.Id.ToString(CultureInfo.InvariantCulture)}&token={Uri.EscapeDataString(token)}";
        await mailer.SendAsync(AccountMail.PasswordReset(site.Current, user, link), cancellationToken);
    }

    private static Task ResetPasswordPageAsync(HttpContext http, IPageRenderer renderer, CancellationToken cancellationToken)
    {
        var error = http.Request.Query["error"].ToString();
        return renderer.RenderPageAsync(
            http,
            "account-reset-password",
            ResetPasswordData(error.Length > 0 ? error : null, http.Request.Query["uid"].ToString(), http.Request.Query["token"].ToString()),
            StatusCodes.Status200OK,
            cancellationToken);
    }

    /// <summary>
    /// 用链接里的 <c>uid</c> 与 <c>token</c> 设新密码。两次不一致或被拒就带错误回去（给了 <c>failureUrl</c> 就 302 到它并带 <c>error=</c>）；
    /// 成功后注销当前 cookie（若有）并 302 到 <c>doneUrl</c>。
    /// </summary>
    private static async Task ResetPasswordAsync(HttpContext http, IAntiforgery antiforgery, IUserDirectory users, IPageRenderer renderer, CancellationToken cancellationToken)
    {
        var form = await http.Request.ReadFormAsync(cancellationToken);
        var uid = form["uid"].ToString();
        var token = form["token"].ToString();
        var doneUrl = LocalUrl(form["doneUrl"].ToString()) ?? DefaultResetDonePath;
        var valid = true;
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            valid = false;
        }

        var error = valid ? await ApplyResetAsync(http, users, uid, token, form, doneUrl, cancellationToken) : FormExpired;
        if (error is null)
        {
            return;
        }

        // 后台重置页（/admin/reset-password）用同一个端点提交：失败回到它自己带着错误整句
        if (LocalUrl(form["failureUrl"].ToString()) is { } failureUrl)
        {
            http.Response.Redirect(failureUrl + (failureUrl.Contains('?') ? '&' : '?') + "error=" + Uri.EscapeDataString(error));
            return;
        }

        await renderer.RenderPageAsync(http, "account-reset-password", ResetPasswordData(error, uid, token), StatusCodes.Status200OK, cancellationToken);
    }

    /// <summary>改密码；成功时写好跳转并返回 <see langword="null"/>，失败返回要显示的整句。</summary>
    private static async Task<string?> ApplyResetAsync(
        HttpContext http,
        IUserDirectory users,
        string uid,
        string token,
        IFormCollection form,
        string doneUrl,
        CancellationToken cancellationToken)
    {
        var password = form["password"].ToString();
        if (!string.Equals(password, form["password2"].ToString(), StringComparison.Ordinal))
        {
            return PasswordMismatch;
        }

        if (!long.TryParse(uid, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || token.Length == 0)
        {
            return LinkExpired;
        }

        var result = await users.ResetPasswordAsync(id, token, password, cancellationToken);
        if (result.Vetoed)
        {
            return result.Messages.Count > 0 ? result.Messages[0] : LinkExpired;
        }

        if (http.User.Identity?.IsAuthenticated == true)
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }

        http.Response.Redirect(doneUrl);
        return null;
    }

    private static Dictionary<string, object?> Data(string? error, string? returnUrl, string? userName, string? notice = null) => new(StringComparer.Ordinal)
    {
        ["error"] = error,
        ["notice"] = notice,
        ["return_url"] = returnUrl,
        ["user_name"] = userName,
        ["action"] = "/account/login",
        ["lost_password_url"] = "/account/lost-password",
    };

    private static Dictionary<string, object?> LostPasswordData(string? message, string? userName, string? resetUrl, string? error = null) => new(StringComparer.Ordinal)
    {
        ["error"] = error,
        ["message"] = message,
        ["user_name"] = userName,
        ["reset_url"] = resetUrl,
        ["action"] = "/account/lost-password",
        ["login_url"] = "/account/login",
    };

    private static Dictionary<string, object?> ResetPasswordData(string? error, string? uid, string? token) => new(StringComparer.Ordinal)
    {
        ["error"] = error,
        ["uid"] = uid,
        ["token"] = token,
        ["action"] = "/account/reset-password",
        ["lost_password_url"] = "/account/lost-password",
    };

    /// <summary>只接受站内路径（防开放跳转）。</summary>
    private static string? LocalUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal) && !value.StartsWith("/\\", StringComparison.Ordinal) ? value : null;
}
