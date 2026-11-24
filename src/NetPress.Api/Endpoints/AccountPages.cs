using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Localization;
using NetPress.Mail;
using NetPress.Rendering;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// 前台账户页面：<c>/account/login</c>（GET 渲染模板 <c>account-login</c>，POST 表单登录）、<c>/account/logout</c>（POST）、<c>/account/denied</c>、
/// <c>/account/lost-password</c> 与 <c>/account/reset-password</c>（找回密码，模板 <c>account-lost-password</c> / <c>account-reset-password</c>）、
/// <c>/account/register</c>（注册，模板 <c>account-register</c>；「成员资格」关着时 404）。主题可整体覆盖模板。
/// 后台的登录、找回密码与注册页也提交到这里（<c>failureUrl</c> / <c>doneUrl</c> / <c>resetUrl</c> 这几个站内地址参数决定去向）。
/// </summary>
public static class AccountPages
{
    /// <summary>申请重置后固定回这一句：账号存不存在都一样，不暴露账号。</summary>
    public static readonly string ResetRequested = I18n.Mark("LostPassword.IfThatAccountExistsAResetLinkHasBeenSent");

    /// <summary>令牌不对、过期或链接缺参数。</summary>
    public static readonly string LinkExpired = I18n.Mark("ResetPassword.ThisLinkIsNoLongerValidRequestANewOne");

    /// <summary>注册成功。</summary>
    public static readonly string Registered = I18n.Mark("Register.RegistrationCompleteCheckYourEmailToSetAPassword");

    /// <summary>注册页的地址（开放注册时登录页与找回密码页也链过去）。</summary>
    public const string RegisterPath = "/account/register";

    /// <summary>缺省的重置页（表单没给 <c>resetUrl</c> 时）。</summary>
    private const string DefaultResetPath = "/account/reset-password";
    private const string LostPasswordPath = "/account/lost-password";
    private const string BrowserFormPrefix = "form:";

    /// <summary>缺省的重置完成去向（表单没给 <c>doneUrl</c> 时）。</summary>
    private const string DefaultResetDonePath = "/account/login?reset=1";

    private static readonly string FormExpired = I18n.Mark("AccountPages.TheFormHasExpiredPleaseTryAgain");

    private static readonly string PasswordMismatch = I18n.Mark("AccountPages.ThePasswordsYouEnteredDoNotMatch");

    // 注册的几句（照 WordPress register_new_user 的措辞）
    private static readonly string NameRequired = I18n.Mark("AccountPages.PleaseEnterAUsername");
    private static readonly string NameTaken = I18n.Mark("AccountPages.ThatUsernameIsAlreadyRegistered");
    private static readonly string EmailInvalid = I18n.Mark("AccountPages.PleaseEnterAValidEmailAddress");
    private static readonly string EmailTaken = I18n.Mark("AccountPages.ThatEmailAddressIsAlreadyRegisteredPleaseChooseAnother");
    private static readonly string TooManyTries = I18n.Mark("AccountPages.TooManyRequestsPleaseTryAgainInAMoment");
    private static readonly string RegistrationFailed = I18n.Mark("AccountPages.RegistrationFailedPleaseTryAgainLater");

    private const string ErrorExpired = "expired";
    private const string ErrorMismatch = "mismatch";
    private const string ErrorInvalid = "invalid";
    private const string ErrorTooMany = "too_many";
    private const string ErrorNameRequired = "username_required";
    private const string ErrorNameTaken = "username_taken";
    private const string ErrorEmailInvalid = "email_invalid";
    private const string ErrorEmailTaken = "email_taken";
    private const string ErrorFailed = "failed";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var account = endpoints.MapGroup("/account").WithTags("账户页面").ExcludeFromDescription();  // i18n: ignore
        account.MapGet("/login", LoginPageAsync);
        account.MapPost("/login", LoginAsync).DisableAntiforgery();
        account.MapPost("/logout", LogoutAsync).DisableAntiforgery();
        account.MapGet("/denied", DeniedAsync);
        account.MapPost("/post-password", PostPasswordAsync).DisableAntiforgery();
        account.MapGet("/lost-password", LostPasswordPageAsync);
        account.MapPost("/lost-password", LostPasswordAsync).DisableAntiforgery();
        account.MapGet("/reset-password", ResetPasswordPageAsync);
        account.MapPost("/reset-password", ResetPasswordAsync).DisableAntiforgery();
        account.MapGet("/register", RegisterPageAsync);
        account.MapPost("/register", RegisterAsync).DisableAntiforgery();
    }

    private static async Task LoginPageAsync(HttpContext http, IPageRenderer renderer, IGeneralSettings settings, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var returnUrl = LocalUrl(http.Request.Query["returnUrl"].ToString());
        if (http.User.Identity?.IsAuthenticated == true)
        {
            http.Response.Redirect(returnUrl ?? "/");
            return;
        }

        // 刚改完密码回到这里（/account/reset-password 的缺省去向带 reset=1）
        var notice = http.Request.Query["reset"].Count > 0 ? translator["Login.PasswordResetPleaseLogIn"].Value : null;
        await renderer.RenderPageAsync(http, "account-login", Data(null, returnUrl, null, notice, await RegisterUrlAsync(settings, cancellationToken)), StatusCodes.Status200OK, cancellationToken);
    }

    private static async Task LoginAsync(HttpContext http, IAntiforgery antiforgery, IUserDirectory users, IGeneralSettings settings, AccountThrottle throttle, IPageRenderer renderer, IStringLocalizer translator, CancellationToken cancellationToken)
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
            await renderer.RenderPageAsync(http, "account-login", Data(translator.Translate(FormExpired), returnUrl, userName, null, await RegisterUrlAsync(settings, cancellationToken)), StatusCodes.Status400BadRequest, cancellationToken);
            return;
        }

        if (userName.Length > 0 && !throttle.TryLogin(http.Connection.RemoteIpAddress, userName))
        {
            await renderer.RenderPageAsync(http, "account-login", Data(translator.Translate(TooManyTries), returnUrl, userName, null, await RegisterUrlAsync(settings, cancellationToken)), StatusCodes.Status429TooManyRequests, cancellationToken);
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

            await renderer.RenderPageAsync(http, "account-login", Data(translator["AccountPages.TheUsernameOrPasswordIsWrongOrTheAccountIs"], returnUrl, userName, null, await RegisterUrlAsync(settings, cancellationToken)), StatusCodes.Status200OK, cancellationToken);
            return;
        }

        await UserEndpoints.SignInAsync(http, user, persistent: form["remember"].Count > 0);
        http.Response.Redirect(returnUrl ?? "/");
    }

    private static async Task LogoutAsync(HttpContext http, IAntiforgery antiforgery, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsync(translator.Translate(FormExpired), cancellationToken);
            return;
        }

        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var form = http.Request.HasFormContentType ? await http.Request.ReadFormAsync(cancellationToken) : null;
        http.Response.Redirect(LocalUrl(form?["returnUrl"].ToString()) ?? "/");
    }

    /// <summary>密码保护的内容：记住输入的密码（cookie，十天）再回到那一页。密码对不对由那一页自己判断（不对就还是密码表单）。</summary>
    private static async Task PostPasswordAsync(HttpContext http, IAntiforgery antiforgery, IContentPasswordGate gate, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsync(translator["AccountPages.TheFormHasExpiredPleaseTryAgain"], cancellationToken);
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var password = form["password"].ToString();
        if (password.Length > 0)
        {
            gate.Unlock(password);
        }

        http.Response.Redirect(LocalUrl(form["returnUrl"].ToString()) ?? "/");
    }

    private static Task DeniedAsync(HttpContext http, IPageRenderer renderer, CancellationToken cancellationToken) =>
        renderer.RenderPageAsync(http, "account-denied", new Dictionary<string, object?>(StringComparer.Ordinal) { ["return_url"] = LocalUrl(http.Request.Query["returnUrl"].ToString()) }, StatusCodes.Status403Forbidden, cancellationToken);

    // ───────────── 找回密码 ─────────────

    private static async Task LostPasswordPageAsync(HttpContext http, IPageRenderer renderer, IGeneralSettings settings, IStringLocalizer translator, CancellationToken cancellationToken) =>
        await renderer.RenderPageAsync(
            http,
            "account-lost-password",
            LostPasswordData(http.Request.Query["sent"].Count > 0 ? translator.Translate(ResetRequested) : null, null,
                RequestedResetUrl(http.Request.Query["resetUrl"].ToString()), http.Request.Query["invalid"] == "1" ? translator.Translate(LinkExpired) : null,
                await RegisterUrlAsync(settings, cancellationToken)),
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
        IGeneralSettings settings,
        AccountThrottle throttle,
        IPageRenderer renderer,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        var form = await http.Request.ReadFormAsync(cancellationToken);
        var userName = form["userName"].ToString().Trim();
        var resetUrl = AllowedResetUrl(form["resetUrl"].ToString());
        var doneUrl = LocalUrl(form["doneUrl"].ToString());
        var registerUrl = await RegisterUrlAsync(settings, cancellationToken);
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            await renderer.RenderPageAsync(http, "account-lost-password", LostPasswordData(null, userName, resetUrl, translator.Translate(FormExpired), registerUrl), StatusCodes.Status400BadRequest, cancellationToken);
            return;
        }

        if (userName.Length > 0 && throttle.TryAddress(http.Connection.RemoteIpAddress, AccountThrottle.ResetScope))
        {
            await SendResetAsync(http, users, site, throttle, userName, resetUrl, cancellationToken);
        }

        var target = QueryHelpers.AddQueryString(doneUrl ?? $"{http.Request.PathBase}{LostPasswordPath}", "sent", "1");
        if (doneUrl is null && resetUrl != DefaultResetPath)
            target = QueryHelpers.AddQueryString(target, "resetUrl", resetUrl);
        http.Response.Redirect(target);
    }

    private static async Task SendResetAsync(
        HttpContext http,
        IUserDirectory users,
        ISiteInfo site,
        AccountThrottle throttle,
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
        await mailer.SendAsync(AccountMail.PasswordReset(http.RequestServices.GetRequiredService<IStringLocalizer>(), site.Current, user, link), cancellationToken);
    }

    private static async Task ResetPasswordPageAsync(HttpContext http, IPageRenderer renderer, IUserDirectory users,
        IDataProtectionProvider protection, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        PrepareResetResponse(http);
        if (http.Request.Query.ContainsKey("uid") || http.Request.Query.ContainsKey("token"))
        {
            var token = http.Request.Query["token"].ToString();
            if (PasswordResetGrant.TryUserId(http.Request.Query["uid"].ToString(), out var id) && PasswordResetGrant.CanUse(token)
                && await users.VerifyPasswordResetTokenAsync(id, token, cancellationToken))
            {
                PasswordResetGrant.Set(http, protection, id, token);
                http.Response.Redirect($"{http.Request.PathBase}{DefaultResetPath}");
            }
            else
            {
                RedirectInvalidReset(http);
            }
            return;
        }

        var grant = PasswordResetGrant.Read(http, protection);
        if (grant is null || !await users.VerifyPasswordResetTokenAsync(grant.UserId, grant.Token, cancellationToken))
        {
            RedirectInvalidReset(http);
            return;
        }

        var error = TranslateError(translator, http.Request.Query["error"].ToString(), LinkExpired);
        await RenderResetFormAsync(http, renderer, error, grant.UserId.ToString(CultureInfo.InvariantCulture),
            BrowserFormPrefix + grant.FormId, grant.FormId, cancellationToken);
    }

    /// <summary>
    /// 用链接里的 <c>uid</c> 与 <c>token</c> 设新密码。两次不一致或被拒就带错误回去（给了 <c>failureUrl</c> 就 302 到它并带 <c>error=</c>）；
    /// 成功后注销当前 cookie（若有）并 302 到 <c>doneUrl</c>。
    /// </summary>
    private static async Task ResetPasswordAsync(HttpContext http, IAntiforgery antiforgery, IUserDirectory users,
        IDataProtectionProvider protection, IPageRenderer renderer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        PrepareResetResponse(http);
        var form = await http.Request.ReadFormAsync(cancellationToken);
        var uid = form["uid"].ToString();
        var token = form["token"].ToString();
        var browserForm = form["resetId"].ToString();
        if (token.StartsWith(BrowserFormPrefix, StringComparison.Ordinal))
            browserForm = token[BrowserFormPrefix.Length..];
        var browserSubmission = form.ContainsKey("resetId") || token.StartsWith(BrowserFormPrefix, StringComparison.Ordinal);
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

        if (browserSubmission)
        {
            var grant = PasswordResetGrant.Read(http, protection);
            if (grant is null || !string.Equals(grant.FormId, browserForm, StringComparison.Ordinal))
            {
                // 旧标签页的表单不能消费另一封刚打开的重置邮件。
                RedirectInvalidReset(http, clear: grant is null);
                return;
            }

            if (!await users.VerifyPasswordResetTokenAsync(grant.UserId, grant.Token, cancellationToken))
            {
                RedirectInvalidReset(http);
                return;
            }

            uid = grant.UserId.ToString(CultureInfo.InvariantCulture);
            token = grant.Token;
        }

        var errorCode = valid ? await ApplyResetAsync(http, users, uid, token, form, doneUrl, cancellationToken) : ErrorExpired;
        if (errorCode is null)
        {
            return;
        }

        // 后台重置页（/admin/reset-password）用同一个端点提交：失败只带固定错误代号回去
        if (!browserSubmission && LocalUrl(form["failureUrl"].ToString()) is { } failureUrl)
        {
            http.Response.Redirect(QueryHelpers.AddQueryString(failureUrl, "error", errorCode));
            return;
        }

        await RenderResetFormAsync(http, renderer, TranslateError(translator, errorCode, LinkExpired), uid, browserSubmission ? BrowserFormPrefix + browserForm : token,
            browserSubmission ? browserForm : null, cancellationToken);
    }

    /// <summary>改密码；成功时写好跳转并返回 <see langword="null"/>，失败返回固定错误代号。</summary>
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
            return ErrorMismatch;
        }

        if (!PasswordResetGrant.TryUserId(uid, out var id) || !PasswordResetGrant.CanUse(token))
        {
            return ErrorInvalid;
        }

        var result = await users.ResetPasswordAsync(id, token, password, cancellationToken);
        if (result.Vetoed)
        {
            return ErrorInvalid;
        }

        if (http.User.Identity?.IsAuthenticated == true)
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }

        PasswordResetGrant.Clear(http);
        http.Response.Redirect(doneUrl);
        return null;
    }

    private static void PrepareResetResponse(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
    }

    private static void RedirectInvalidReset(HttpContext http, bool clear = true)
    {
        if (clear)
            PasswordResetGrant.Clear(http);
        http.Response.Redirect($"{http.Request.PathBase}{LostPasswordPath}?invalid=1");
    }

    private static Task RenderResetFormAsync(HttpContext http, IPageRenderer renderer, string? error, string? uid, string? token,
        string? formId, CancellationToken cancellationToken)
    {
        AccountPasswordAssets.Enqueue(http.RequestServices);
        return renderer.RenderPageAsync(http, "account-reset-password", ResetPasswordData(error, uid, token, formId),
            StatusCodes.Status200OK, cancellationToken);
    }

    // ───────────── 注册 ─────────────

    /// <summary>注册页；「成员资格」关着时整条路都不存在（404，同 41 的验收）。</summary>
    private static async Task RegisterPageAsync(HttpContext http, IPageRenderer renderer, IGeneralSettings settings, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!(await settings.GetAsync(cancellationToken)).Membership)
        {
            await NotFoundAsync(http, renderer, cancellationToken);
            return;
        }

        var error = TranslateError(translator, http.Request.Query["error"].ToString(), RegistrationFailed);
        await renderer.RenderPageAsync(
            http,
            "account-register",
            RegisterData(
                http.Request.Query["registered"].Count > 0 ? translator.Translate(Registered) : null,
                error,
                http.Request.Query["userName"].ToString(),
                http.Request.Query["email"].ToString(),
                RequestedResetUrl(http.Request.Query["resetUrl"].ToString())),
            StatusCodes.Status200OK,
            cancellationToken);
    }

    /// <summary>
    /// 注册：校验用户名与邮箱（照 WordPress 的措辞），建一个还没密码的用户（角色取「新用户默认角色」），
    /// 发「你的账户」邮件让他照链接设密码。给了 <c>doneUrl</c>（后台页用）就 302 到它并带 <c>registered=1</c>；
    /// 失败给了 <c>failureUrl</c> 就 302 回去带 <c>error=</c> 与填过的值。同一来源十分钟最多 5 次。
    /// </summary>
    private static async Task RegisterAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IUserDirectory users,
        IRoleDirectory roles,
        IGeneralSettings settings,
        ISiteInfo site,
        AccountThrottle throttle,
        IPageRenderer renderer,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        var general = await settings.GetAsync(cancellationToken);
        if (!general.Membership)
        {
            await NotFoundAsync(http, renderer, cancellationToken);
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var userName = form["userName"].ToString().Trim();
        var email = form["email"].ToString().Trim();
        var resetUrl = AllowedResetUrl(form["resetUrl"].ToString());
        var doneUrl = LocalUrl(form["doneUrl"].ToString());
        var valid = true;
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            valid = false;
        }

        // 先记限速：错的尝试也算一次，免得这几句错误提示变成查账号的工具
        var errorCode = !valid ? ErrorExpired
            : !throttle.TryAddress(http.Connection.RemoteIpAddress, AccountThrottle.RegisterScope) ? ErrorTooMany
            : await CreateAsync(http, users, roles, site, general, userName, email, resetUrl, translator, cancellationToken);
        if (errorCode is null)
        {
            if (doneUrl is not null)
            {
                http.Response.Redirect(doneUrl + (doneUrl.Contains('?') ? '&' : '?') + "registered=1");
                return;
            }

            await renderer.RenderPageAsync(http, "account-register", RegisterData(translator.Translate(Registered), null, null, null, resetUrl), StatusCodes.Status200OK, cancellationToken);
            return;
        }

        if (LocalUrl(form["failureUrl"].ToString()) is { } failureUrl)
        {
            http.Response.Redirect(
                failureUrl + (failureUrl.Contains('?') ? '&' : '?')
                + "error=" + Uri.EscapeDataString(errorCode)
                + "&userName=" + Uri.EscapeDataString(userName)
                + "&email=" + Uri.EscapeDataString(email));
            return;
        }

        await renderer.RenderPageAsync(http, "account-register", RegisterData(null, TranslateError(translator, errorCode, RegistrationFailed), userName, email, resetUrl), valid ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest, cancellationToken);
    }

    /// <summary>校验并建号、发信；成功返回 <see langword="null"/>，失败返回固定错误代号。</summary>
    private static async Task<string?> CreateAsync(
        HttpContext http,
        IUserDirectory users,
        IRoleDirectory roles,
        ISiteInfo site,
        GeneralSettings general,
        string userName,
        string email,
        string resetUrl,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (userName.Length == 0)
        {
            return ErrorNameRequired;
        }

        if (await users.FindByNameAsync(userName, cancellationToken) is not null)
        {
            return ErrorNameTaken;
        }

        if (email.Length == 0 || !System.Net.Mail.MailAddress.TryCreate(email, out var address) || address.Address != email)
        {
            return ErrorEmailInvalid;
        }

        if (await users.FindByEmailAsync(email, cancellationToken) is not null)
        {
            return ErrorEmailTaken;
        }

        // 设置里的角色被删过就退回订阅者
        var role = await roles.FindAsync(general.DefaultRole, cancellationToken) is null ? CoreRoles.Subscriber : general.DefaultRole;
        // 注册的人还没有密码，只能照邮件里的链接设；这里先放一个没人知道的随机串占位（设密码时换掉）
        var result = await users.SaveAsync(
            new UserDraft { UserName = userName, Email = email, DisplayName = userName, Roles = [role] },
            Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(30)),
            cancellationToken);
        if (result.Vetoed)
        {
            return ErrorFailed;
        }

        var user = result.User!;
        if (http.RequestServices.GetService<IMailer>() is { } mailer && await users.CreatePasswordResetTokenAsync(user.Id, cancellationToken) is { } token)
        {
            var query = resetUrl.Contains('?') ? '&' : '?';
            var link = $"{site.Current.Absolute(resetUrl)}{query}uid={user.Id.ToString(CultureInfo.InvariantCulture)}&token={Uri.EscapeDataString(token)}";
            await mailer.SendAsync(AccountMail.NewUser(translator, site.Current, user, link), cancellationToken);
        }

        return null;
    }

    /// <summary>开放注册时给模板一个注册页地址；关着就不给（模板据此决定画不画那个链接）。</summary>
    private static async Task<string?> RegisterUrlAsync(IGeneralSettings settings, CancellationToken cancellationToken) =>
        (await settings.GetAsync(cancellationToken)).Membership ? RegisterPath : null;

    private static Task NotFoundAsync(HttpContext http, IPageRenderer renderer, CancellationToken cancellationToken) =>
        renderer.RenderPageAsync(http, "404", new Dictionary<string, object?>(StringComparer.Ordinal), StatusCodes.Status404NotFound, cancellationToken);

    private static Dictionary<string, object?> Data(string? error, string? returnUrl, string? userName, string? notice = null, string? registerUrl = null) => new(StringComparer.Ordinal)
    {
        ["error"] = error,
        ["notice"] = notice,
        ["return_url"] = returnUrl,
        ["user_name"] = userName,
        ["action"] = "/account/login",
        ["lost_password_url"] = "/account/lost-password",
        ["register_url"] = registerUrl,
    };

    private static Dictionary<string, object?> LostPasswordData(string? message, string? userName, string? resetUrl, string? error = null, string? registerUrl = null) => new(StringComparer.Ordinal)
    {
        ["error"] = error,
        ["message"] = message,
        ["user_name"] = userName,
        ["reset_url"] = resetUrl,
        ["action"] = "/account/lost-password",
        ["login_url"] = "/account/login",
        ["register_url"] = registerUrl,
    };

    private static Dictionary<string, object?> RegisterData(string? message, string? error, string? userName, string? email, string? resetUrl) => new(StringComparer.Ordinal)
    {
        ["error"] = error,
        ["message"] = message,
        ["user_name"] = userName,
        ["email"] = email,
        ["reset_url"] = resetUrl,
        ["action"] = RegisterPath,
        ["login_url"] = "/account/login",
        ["lost_password_url"] = "/account/lost-password",
    };

    private static Dictionary<string, object?> ResetPasswordData(string? error, string? uid, string? token, string? formId) => new(StringComparer.Ordinal)
    {
        ["error"] = error,
        ["uid"] = uid,
        ["token"] = token,
        ["reset_id"] = formId,
        ["action"] = "/account/reset-password",
        ["lost_password_url"] = "/account/lost-password",
    };

    /// <summary>只接受站内路径（防开放跳转）。</summary>
    private static string? LocalUrl(string? value) => NetPress.Kernel.Http.UrlSafety.TryLocal(value);

    private static string AllowedResetUrl(string? value) =>
        value is DefaultResetPath or "/admin/reset-password" ? value : DefaultResetPath;

    private static string? RequestedResetUrl(string? value) =>
        string.IsNullOrEmpty(value) ? null : AllowedResetUrl(value);

    private static string? TranslateError(IStringLocalizer translator, string? code, string fallbackKey) => code switch
    {
        null or "" => null,
        ErrorExpired => translator.Translate(FormExpired),
        ErrorMismatch => translator.Translate(PasswordMismatch),
        ErrorInvalid => translator.Translate(LinkExpired),
        ErrorTooMany => translator.Translate(TooManyTries),
        ErrorNameRequired => translator.Translate(NameRequired),
        ErrorNameTaken => translator.Translate(NameTaken),
        ErrorEmailInvalid => translator.Translate(EmailInvalid),
        ErrorEmailTaken => translator.Translate(EmailTaken),
        ErrorFailed => translator.Translate(RegistrationFailed),
        _ => translator.Translate(fallbackKey),
    };
}
