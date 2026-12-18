using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Users;

namespace NetPress.Identity;

/// <summary>登录票据绑定账户的安全戳；每次请求检查密码变更、锁定和账户删除。</summary>
internal static class CookieSession
{
    public static async Task SigningInAsync(CookieSigningInContext context)
    {
        var services = context.HttpContext.RequestServices;
        var userId = context.Principal!.GetUserId();
        var db = services.GetRequiredService<NetPressDbContext>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var account = (userId is { } id
            ? await db.Users.AsNoTracking()
                .Where(u => u.Id == id)
                .Select(static u => new { u.LockoutEnd, u.SecurityStamp })
                .SingleOrDefaultAsync(context.HttpContext.RequestAborted)
            : null) ?? throw new InvalidOperationException("登录账户不存在");

        if (UserLockout.IsActive(account.LockoutEnd, now))
        {
            throw new UserException($"用户 {userId} 已被锁定，无法签发登录会话");
        }

        var claimType = services.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.SecurityStampClaimType;
        ((ClaimsIdentity)context.Principal!.Identity!).AddClaim(new Claim(claimType, account.SecurityStamp ?? ""));
    }

    public static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var services = context.HttpContext.RequestServices;
        var claimType = services.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.SecurityStampClaimType;
        var stamp = context.Principal!.FindFirstValue(claimType);
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var authContext = services.GetService<RequestAuthContext>();

        bool valid;
        if (authContext is not null)
        {
            if (context.Principal!.GetUserId() is { } userId)
            {
                var snapshot = await authContext.GetAsync(userId, context.HttpContext.RequestAborted);
                valid = snapshot.Exists && !UserLockout.IsActive(snapshot.LockoutEnd, now)
                    && stamp is not null && string.Equals(stamp, snapshot.SecurityStamp, StringComparison.Ordinal);
            }
            else
            {
                valid = false;
            }
        }
        else
        {
            var users = services.GetRequiredService<UserManager<UserRecord>>();
            var account = await users.GetUserAsync(context.Principal!);
            valid = account is not null && !UserLockout.IsActive(account.LockoutEnd, now)
                && stamp is not null && string.Equals(stamp, account.SecurityStamp, StringComparison.Ordinal);
        }

        if (!valid)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(context.Scheme.Name);
        }
    }
}
