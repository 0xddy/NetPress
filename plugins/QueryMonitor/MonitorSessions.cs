using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Users;

namespace NetPress.Plugins.QueryMonitor;

internal sealed record MonitorSessionStatus(bool Enabled);
internal sealed record MonitorAccess(long UserId, string? Session = null);

/// <summary>匿名浏览调试授权。每个签发者只保留一份，可撤销；每次使用时复核签发者的账户与当前权限。</summary>
internal sealed class MonitorSessions(TimeProvider clock)
{
    private const string Cookie = "np.query-monitor";
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Grant> _grants = new(StringComparer.Ordinal);
    private sealed record Grant(long UserId, DateTimeOffset Expires);

    internal void Change(HttpContext http, long userId, bool enabled)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            foreach (var key in _grants.Where(p => p.Value.UserId == userId || p.Value.Expires <= now).Select(p => p.Key).ToArray())
                _grants.Remove(key);
            var options = new CookieOptions { HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/" };
            if (enabled)
            {
                var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                options.Expires = now.AddDays(2);
                _grants.Add(key, new Grant(userId, options.Expires.Value));
                http.Response.Cookies.Append(Cookie, key, options);
            }
            else
            {
                http.Response.Cookies.Delete(Cookie, options);
            }
        }
    }

    internal bool IsEnabled(HttpContext http, long userId) => FromCookie(http)?.UserId == userId;

    private MonitorAccess? FromCookie(HttpContext http)
    {
        if (!http.Request.Cookies.TryGetValue(Cookie, out var key) || key.Length != 64)
            return null;
        lock (_gate)
        {
            if (!_grants.TryGetValue(key, out var grant))
                return null;
            if (grant.Expires > clock.GetUtcNow())
                return new MonitorAccess(grant.UserId, key);
            _grants.Remove(key);
            return null;
        }
    }

    internal async ValueTask<MonitorAccess?> AccessAsync(HttpContext http)
    {
        var services = http.RequestServices;
        var checker = services.GetRequiredService<ICapabilityChecker>();
        if (http.User.Identity?.IsAuthenticated == true)
        {
            return http.User.GetUserId() is { } userId && await checker.HasAsync(http.User, QueryMonitorPlugin.View, http.RequestAborted)
                ? new MonitorAccess(userId) : null;
        }

        // 令牌的权限范围始终有效；只允许在浏览器中运用调试授权。
        if (http.Request.Headers.ContainsKey("Authorization") || FromCookie(http) is not { } grant)
            return null;
        var user = await services.GetRequiredService<IUserDirectory>().GetAsync(grant.UserId, http.RequestAborted);
        return user is { IsLockedOut: false } &&
            await checker.HasAsync(NetPressClaims.ForUser(user.Id, user.UserName), QueryMonitorPlugin.View, http.RequestAborted)
            ? grant : null;
    }
}
