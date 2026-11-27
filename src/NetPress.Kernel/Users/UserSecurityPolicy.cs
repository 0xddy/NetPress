using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using NetPress.Users;

namespace NetPress.Kernel.Users;

/// <summary>
/// 后台与 REST API 共用的用户凭据与会话安全策略：统一令牌态判定、直连 Cookie 会话校验、跨角色凭据修改门禁与注册默认角色权限检查。
/// </summary>
public static class UserSecurityPolicy
{
    /// <summary>当前请求是否经由访问令牌（PAT 或 OAuth Bearer）认证。</summary>
    /// <param name="principal">当前身份。</param>
    /// <param name="request">当前 HTTP 请求（可选，传入时同时拦截携带 Bearer 头的请求）。</param>
    /// <returns>经由令牌认证返回 <see langword="true"/>。</returns>
    public static bool IsTokenAuthenticated(ClaimsPrincipal principal, HttpRequest? request = null)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.HasClaim(static c => c.Type is NetPressClaims.TokenId or NetPressClaims.OAuthClientId))
        {
            return true;
        }

        return request is not null
            && request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>当前请求是否为目标用户本人的直接 Cookie 会话（排除任何 Bearer / PAT / OAuth 请求或跨用户 Cookie）。</summary>
    /// <param name="http">当前 HTTP 上下文。</param>
    /// <param name="cookieResult">变更安全戳前对 Cookie 方案认证得到的结果。</param>
    /// <param name="targetUserId">要保留会话的目标用户 ID。</param>
    /// <returns>可以安全重发当前浏览器 Cookie 时返回 <see langword="true"/>。</returns>
    public static bool IsDirectCookieSession(HttpContext http, AuthenticateResult cookieResult, long targetUserId)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(cookieResult);
        return !IsTokenAuthenticated(http.User, http.Request)
            && http.User.GetUserId() == targetUserId
            && cookieResult.Succeeded
            && cookieResult.Principal?.GetUserId() == targetUserId;
    }

    /// <summary>邮箱是否发生了实际变更（忽略首尾空白与大小写）。</summary>
    /// <param name="existingEmail">现有邮箱。</param>
    /// <param name="candidateEmail">提交的邮箱；为 <see langword="null"/> 视为未修改。</param>
    /// <returns>邮箱实际变化返回 <see langword="true"/>。</returns>
    public static bool EmailChanged(string existingEmail, string? candidateEmail) =>
        candidateEmail is not null
        && !string.Equals(existingEmail.Trim(), candidateEmail.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>修改他人密码或邮箱时是否必须具备 <see cref="Capabilities.UsersPromote"/>（防止低权账户接管管理员或跨角色账户）。</summary>
    /// <param name="principal">调用者身份。</param>
    /// <param name="target">目标用户。</param>
    /// <param name="users">用户目录。</param>
    /// <param name="checker">能力检查器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>调用者缺少所需权限时返回 <see langword="true"/>。</returns>
    public static async Task<bool> RequiresPromoteForCredentialChangeAsync(
        ClaimsPrincipal principal,
        User target,
        IUserDirectory users,
        ICapabilityChecker checker,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(checker);
        if (await checker.HasAsync(principal, Capabilities.UsersPromote, cancellationToken))
        {
            return false;
        }

        if (target.Roles.Contains(CoreRoles.Administrator, StringComparer.Ordinal))
        {
            return true;
        }

        if (principal.GetUserId() is not { } callerId || await users.GetAsync(callerId, cancellationToken) is not { } caller)
        {
            return true;
        }

        return target.Roles.Any(role => !caller.Roles.Contains(role, StringComparer.Ordinal));
    }

    /// <summary>修改新用户默认角色或开启非订阅者开放注册时是否必须具备 <see cref="Capabilities.UsersPromote"/>。</summary>
    /// <param name="principal">调用者身份。</param>
    /// <param name="currentMembership">当前是否开放注册。</param>
    /// <param name="currentDefaultRole">当前新用户默认角色。</param>
    /// <param name="nextMembership">目标是否开放注册。</param>
    /// <param name="nextDefaultRole">目标新用户默认角色。</param>
    /// <param name="checker">能力检查器。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>需要 <see cref="Capabilities.UsersPromote"/> 且调用者不具备时返回 <see langword="true"/>。</returns>
    public static async Task<bool> RequiresPromoteForRegistrationSettingsAsync(
        ClaimsPrincipal principal,
        bool currentMembership,
        string currentDefaultRole,
        bool nextMembership,
        string nextDefaultRole,
        ICapabilityChecker checker,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(checker);
        var roleChanged = !string.Equals(currentDefaultRole, nextDefaultRole, StringComparison.Ordinal);
        var enablingPrivilegedMembership = !currentMembership && nextMembership
            && !string.Equals(nextDefaultRole, CoreRoles.Subscriber, StringComparison.Ordinal);
        if (!roleChanged && !enablingPrivilegedMembership)
        {
            return false;
        }

        return !await checker.HasAsync(principal, Capabilities.UsersPromote, cancellationToken);
    }
}
