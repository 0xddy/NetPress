using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Users;
using OpenIddict.Abstractions;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NetPress.Identity;

/// <summary>每次 OAuth 访问都检查当前账户与安全戳，重用实时角色能力和令牌范围。</summary>
internal sealed class OAuthIdentityValidator(NetPressDbContext db, TimeProvider time, RequestAuthContext? authContext = null)
    : IOpenIddictValidationHandler<OpenIddictValidationEvents.ProcessAuthenticationContext>
{
    public async ValueTask HandleAsync(OpenIddictValidationEvents.ProcessAuthenticationContext context)
    {
        if (context.AccessTokenPrincipal is not { } principal)
        {
            return;
        }

        if (authContext is not null)
        {
            if (!long.TryParse(principal.GetClaim(Claims.Subject), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                context.Reject(Errors.InvalidToken, "账户状态已变化，请重新授权");
                return;
            }

            var snapshot = await authContext.GetAsync(id, context.CancellationToken);
            if (!snapshot.Exists || UserLockout.IsActive(snapshot.LockoutEnd, time.GetUtcNow())
                || principal.GetClaim(OAuthIdentity.StampClaim) is not { } stamp || stamp != snapshot.SecurityStamp)
            {
                context.Reject(Errors.InvalidToken, "账户状态已变化，请重新授权");
                return;
            }

            principal.SetClaim(NetPressClaims.UserId, id.ToString(CultureInfo.InvariantCulture));
            principal.SetClaim(NetPressClaims.UserName, snapshot.UserName);
            principal.SetClaim(NetPressClaims.TokenScopes, string.Join(' ', principal.GetScopes()));
            return;
        }

        var account = await OAuthIdentity.LoadAsync(principal, db, time, context.CancellationToken);
        if (account is null)
        {
            context.Reject(Errors.InvalidToken, "账户状态已变化，请重新授权");
            return;
        }

        principal.SetClaim(NetPressClaims.UserId, account.Id.ToString(CultureInfo.InvariantCulture));
        principal.SetClaim(NetPressClaims.UserName, account.UserName);
        principal.SetClaim(NetPressClaims.TokenScopes, string.Join(' ', principal.GetScopes()));
    }
}

/// <summary>授权码兑换与资源访问共用的账户校验。</summary>
internal static class OAuthIdentity
{
    public const string StampClaim = "np:oauth-security-stamp";

    public static async Task<UserRecord?> LoadAsync(ClaimsPrincipal principal, NetPressDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!long.TryParse(principal.GetClaim(Claims.Subject), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }

        var account = await db.Users.AsNoTracking().SingleOrDefaultAsync(user => user.Id == id, cancellationToken);
        return account is not null && !UserLockout.IsActive(account.LockoutEnd, time.GetUtcNow())
            && principal.GetClaim(StampClaim) is { } stamp && stamp == account.SecurityStamp
            ? account
            : null;
    }
}
