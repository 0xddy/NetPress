using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data.Entities;
using NetPress.Kernel.Users;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>
/// 登录会话（照 WordPress 的「注销除此之外的所有会话」/「注销所有会话」）：NetPress 的登录 cookie 绑着账户的安全戳，每个请求都核对一遍，
/// 换掉安全戳就让这个账户所有已登录的地方失效；是自己时立刻用新戳重发当前这个浏览器的 cookie，所以只有「别处」被注销。
/// 改自己的密码也会换安全戳（Identity 的规矩），之后同样要重发 cookie，不然改完密码当前页也掉线（WordPress 改密码后照样保持登录）。
/// </summary>
public static class AdminSessions
{
    /// <summary>注销某个用户在所有地方的登录；是当前用户时保留当前这个浏览器。</summary>
    /// <param name="http">当前请求。</param>
    /// <param name="userId">要注销的用户。</param>
    /// <returns>用户不存在时为 <see langword="false"/>。</returns>
    public static async Task<bool> DestroyAsync(HttpContext http, long userId)
    {
        ArgumentNullException.ThrowIfNull(http);
        var users = http.RequestServices.GetRequiredService<UserManager<UserRecord>>();
        var account = await users.FindByIdAsync(userId.ToString(CultureInfo.InvariantCulture));
        if (account is null)
        {
            return false;
        }

        // 先取当前 cookie 的属性（换戳之后再认证就不认了）；仅直接 Cookie 会话且与目标用户一致时才保留当前浏览器
        var current = !UserSecurityPolicy.IsTokenAuthenticated(http.User, http.Request) && http.User.GetUserId() == userId
            ? await CurrentAsync(http)
            : null;
        await users.UpdateSecurityStampAsync(account);
        if (current is not null && UserSecurityPolicy.IsDirectCookieSession(http, current, userId))
        {
            await ReissueAsync(http, current, userId, account.UserName ?? "");
        }

        return true;
    }

    /// <summary>当前浏览器的 cookie 登录（要在换安全戳之前取：换了之后再认证就不认了）。</summary>
    /// <param name="http">当前请求。</param>
    /// <returns>认证结果。</returns>
    public static Task<AuthenticateResult> CurrentAsync(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    /// <summary>安全戳换过之后，用新戳重发当前浏览器的登录 cookie（签发时 cookie 事件会写进最新的安全戳），保留「记住我」；不是目标用户本人的直接 cookie 登录就什么都不做。</summary>
    /// <param name="http">当前请求。</param>
    /// <param name="current">换戳之前取的 <see cref="CurrentAsync"/>。</param>
    /// <param name="userId">当前用户。</param>
    /// <param name="userName">登录名。</param>
    /// <returns>任务。</returns>
    public static Task ReissueAsync(HttpContext http, AuthenticateResult current, long userId, string userName)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(current);
        if (!UserSecurityPolicy.IsDirectCookieSession(http, current, userId))
        {
            return Task.CompletedTask;
        }

        var cookieUserId = current.Principal!.GetUserId()!.Value;
        var cookieUserName = current.Principal!.FindFirst(NetPressClaims.UserName)?.Value is { Length: > 0 } name ? name : userName;
        return SignInAsync(http, cookieUserId, cookieUserName, current.Properties);
    }

    private static Task SignInAsync(HttpContext http, long userId, string userName, AuthenticationProperties? properties)
    {
        var identity = new ClaimsIdentity(
            [new Claim(NetPressClaims.UserId, userId.ToString(CultureInfo.InvariantCulture)), new Claim(NetPressClaims.UserName, userName)],
            CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), properties ?? new AuthenticationProperties());
    }
}
