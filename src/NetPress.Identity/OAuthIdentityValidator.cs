using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Shells;
using NetPress.Sites;
using NetPress.Users;
using OpenIddict.Abstractions;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NetPress.Identity;

/// <summary>每次 OAuth 访问都校验目标资源受众并检查当前账户与安全戳，重用实时角色能力和令牌范围。</summary>
internal sealed class OAuthIdentityValidator(
    NetPressDbContext db,
    TimeProvider time,
    ISiteInfo site,
    IHttpContextAccessor httpContextAccessor,
    ShellDescriptor? descriptor = null,
    RequestAuthContext? authContext = null)
    : IOpenIddictValidationHandler<OpenIddictValidationEvents.ProcessAuthenticationContext>
{
    public async ValueTask HandleAsync(OpenIddictValidationEvents.ProcessAuthenticationContext context)
    {
        if (context.AccessTokenPrincipal is not { } principal)
        {
            return;
        }

        // 按 RFC 8707 与 MCP 授权规范强制按端点路径隔离受众：REST 令牌不得访问 MCP，MCP 令牌也不得越权访问普通 REST。
        var expectedAudience = OAuthServices.ExpectedAudience(site, httpContextAccessor.HttpContext?.Request, descriptor);
        if (!principal.HasAudience(expectedAudience))
        {
            context.Reject(Errors.InvalidToken, "令牌未授权访问当前资源");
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

            ApplyIdentityClaims(principal, id, snapshot.UserName);
            return;
        }

        var account = await OAuthIdentity.LoadAsync(principal, db, time, context.CancellationToken);
        if (account is null)
        {
            context.Reject(Errors.InvalidToken, "账户状态已变化，请重新授权");
            return;
        }

        ApplyIdentityClaims(principal, account.Id, account.UserName);
    }

    private static void ApplyIdentityClaims(
        ClaimsPrincipal principal,
        long userId,
        string? userName)
    {
        if (principal.Identity is ClaimsIdentity identity)
        {
            foreach (var stale in identity.Claims
                .Where(c => c.Type == identity.RoleClaimType
                    || c.Type == ClaimTypes.Role
                    || c.Type == RoleClaimsTransformation.LoadedMarker)
                .ToList())
            {
                identity.RemoveClaim(stale);
            }
        }

        principal.SetClaim(NetPressClaims.UserId, userId.ToString(CultureInfo.InvariantCulture));
        principal.SetClaim(NetPressClaims.UserName, userName);
        if (!principal.HasClaim(static c => c.Type == NetPressClaims.OAuthClientId))
        {
            var clientId = principal.GetPresenters().FirstOrDefault()
                ?? principal.GetClaim(Claims.ClientId)
                ?? "oauth";
            principal.SetClaim(NetPressClaims.OAuthClientId, clientId);
        }

        // 仅保留业务能力范围（剥离 offline_access 等协议范围）；为空时显式清除声明，由 CapabilityChecker 闭式清零。
        var capabilityScopes = OAuthScopes.FilterCapabilityScopes(principal.GetScopes());
        principal.SetClaim(NetPressClaims.TokenScopes, capabilityScopes.Length == 0 ? null : string.Join(' ', capabilityScopes));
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
