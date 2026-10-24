using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetPress.Data.Entities;

namespace NetPress.Identity;

/// <summary>登录票据绑定账户的安全戳；每次请求检查密码变更、锁定和账户删除。</summary>
internal static class CookieSession
{
    public static async Task SigningInAsync(CookieSigningInContext context)
    {
        var services = context.HttpContext.RequestServices;
        var users = services.GetRequiredService<UserManager<UserRecord>>();
        var account = await users.GetUserAsync(context.Principal!) ?? throw new InvalidOperationException("登录账户不存在");
        var claimType = services.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.SecurityStampClaimType;
        ((ClaimsIdentity)context.Principal!.Identity!).AddClaim(new Claim(claimType, await users.GetSecurityStampAsync(account)));
    }

    public static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var services = context.HttpContext.RequestServices;
        var users = services.GetRequiredService<UserManager<UserRecord>>();
        var account = await users.GetUserAsync(context.Principal!);
        var claimType = services.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.SecurityStampClaimType;
        var stamp = context.Principal!.FindFirstValue(claimType);
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        if (account is null || account.LockoutEnd > now || stamp is null || !string.Equals(stamp, account.SecurityStamp, StringComparison.Ordinal))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(context.Scheme.Name);
        }
    }
}
