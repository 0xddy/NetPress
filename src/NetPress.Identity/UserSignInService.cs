using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Transactions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Kernel.Http;
using NetPress.Users;

namespace NetPress.Identity;

/// <summary>
/// 统一交互式登录签发服务：签发认证 Cookie，在独立作用域以防倒退条件原子更新 <c>last_login_at</c> / <c>last_login_ip</c>，
/// 并触发 <see cref="UserHooks.SignedIn"/>。更新失败只记告警日志，不阻断正常登录。请求作用域。
/// </summary>
public sealed class UserSignInService(
    IServiceScopeFactory scopeFactory,
    IHooks hooks,
    TimeProvider time,
    ILogger<UserSignInService> logger,
    IHostApplicationLifetime? lifetime = null) : IUserSignInService
{
    private const int MaxLoginIpLength = 45;
    private static readonly TimeSpan RecordTimeout = TimeSpan.FromSeconds(3);

    /// <inheritdoc />
    public async Task SignInAsync(
        HttpContext http,
        User user,
        bool persistent = false,
        string method = SignInMethods.Cookie,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(method);

        var identity = new ClaimsIdentity(
            [
                new Claim(NetPressClaims.UserId, user.Id.ToString(CultureInfo.InvariantCulture)),
                new Claim(NetPressClaims.UserName, user.UserName),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);
        await http.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = persistent });

        var ip = ClientAddresses.Normalize(http.Connection.RemoteIpAddress);
        await TryRecordAsync(user.Id, time.GetUtcNow(), ip, cancellationToken);
        await hooks.DoAsync(UserHooks.SignedIn, new UserSignedIn(user.Id, user.UserName, method, ip), cancellationToken);
    }

    /// <summary>以防倒退条件原子更新指定用户的最后登录时间（微秒精度）与纯 IP，不改动资料版本号与更新时间。</summary>
    /// <param name="db">数据库上下文。</param>
    /// <param name="userId">用户 ID。</param>
    /// <param name="at">本次成功登录时刻。</param>
    /// <param name="ip">原始或已归一的客户端 IP；合法纯 IP（含可剥离端口形式）才落库，其余置 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>受影响行数（0 表示已存在更新记录、同微秒写入或资料行不存在）。</returns>
    public static Task<int> RecordLastLoginAsync(
        NetPressDbContext db,
        long userId,
        DateTimeOffset at,
        string? ip,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rawUtc = at.UtcDateTime;
        var utc = new DateTime(rawUtc.Ticks - (rawUtc.Ticks % TimeSpan.TicksPerMicrosecond), DateTimeKind.Utc);
        var normalizedIp = NormalizeLoginIp(ip);
        return db.UserProfiles
            .Where(p => p.UserId == userId && (p.LastLoginAt == null || p.LastLoginAt < utc))
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(static p => p.LastLoginAt, utc)
                    .SetProperty(static p => p.LastLoginIp, normalizedIp),
                cancellationToken);
    }

    /// <summary>严格归一登录来源 IP：仅保留合法单个 IPv4/IPv6 地址，剥离端口、IPv4 映射前缀与区域 ID，拒绝逗号链与超长或非法串。</summary>
    /// <param name="ip">来源 IP 文本。</param>
    /// <returns>纯净 IP；无法解析或超出列宽时返回 <see langword="null"/>。</returns>
    public static string? NormalizeLoginIp(string? ip)
    {
        var trimmed = ip?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Contains(',', StringComparison.Ordinal))
        {
            return null;
        }

        string? normalized = null;
        if ((trimmed.Contains('.', StringComparison.Ordinal) || trimmed.Contains(':', StringComparison.Ordinal))
            && IPAddress.TryParse(trimmed, out var parsedAddress))
        {
            normalized = ClientAddresses.Normalize(parsedAddress);
        }
        else if ((trimmed.Contains('.', StringComparison.Ordinal) || trimmed.StartsWith('['))
            && IPEndPoint.TryParse(trimmed, out var parsedEndPoint))
        {
            normalized = ClientAddresses.Normalize(parsedEndPoint.Address);
        }

        return normalized is { Length: > 0 and <= MaxLoginIpLength } ? normalized : null;
    }

    private async Task TryRecordAsync(long userId, DateTimeOffset at, string? ip, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                lifetime?.ApplicationStopping ?? CancellationToken.None);
            writeCts.CancelAfter(RecordTimeout);

            // 抑制外部 ambient TransactionScope，避免与请求上下文事务互相污染；同时用独立作用域隔离 ChangeTracker。
            using var suppressed = Transaction.Current is null
                ? null
                : new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled);
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await RecordLastLoginAsync(db, userId, at, ip, writeCts.Token);
            suppressed?.Complete();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 请求主动取消时不记数据库异常告警。
        }
        catch (Exception ex)
        {
            IdentityLog.LastLoginRecordFailed(logger, userId, ex);
        }
    }
}
