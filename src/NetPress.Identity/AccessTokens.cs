using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Contents.Fields;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Users;
using OpenIddict.Validation.AspNetCore;

namespace NetPress.Identity;

/// <summary>认证方案名。</summary>
public static class NetPressAuthentication
{
    /// <summary>默认方案：按请求选 cookie 或令牌。</summary>
    public const string DefaultScheme = "NetPress";

    /// <summary>cookie 方案（后台、同源前端）。</summary>
    public const string CookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;

    /// <summary>个人访问令牌方案（<c>Authorization: Bearer np_…</c>）。</summary>
    public const string TokenScheme = "NetPressToken";

    /// <summary>OAuth 访问令牌的验证方案。</summary>
    public const string OAuthScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;

    /// <summary>请求是否带着 Bearer 令牌。</summary>
    /// <param name="request">请求。</param>
    /// <returns>是则为 <see langword="true"/>。</returns>
    public static bool HasBearerToken(Microsoft.AspNetCore.Http.HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>这个身份是不是 cookie 登录的（API 的写操作要带防伪头）。</summary>
    /// <param name="principal">身份。</param>
    /// <returns>是则为 <see langword="true"/>。</returns>
    public static bool IsCookieAuthenticated(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.Identity?.IsAuthenticated == true && principal.Identities.Any(static i => i.AuthenticationType == CookieScheme);
    }
}

/// <summary><see cref="IAccessTokenService"/> 的实现：令牌形如 <c>np_{8 位前缀}_{32 位随机}</c>，库里只存整段的 SHA-256。</summary>
public sealed class AccessTokenService : IAccessTokenService
{
    private const string TokenPrefix = "np_";
    private const int PrefixLength = 8;
    private const int SecretLength = 32;

    private readonly NetPressDbContext _db;
    private readonly IUserDirectory _users;
    private readonly TimeProvider _time;
    private readonly IDatabaseProvider? _provider;

    /// <summary>创建服务。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="users">用户目录。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="provider">数据库提供者（可选，用于检测前缀唯一约束冲突重试）。</param>
    public AccessTokenService(NetPressDbContext db, IUserDirectory users, TimeProvider timeProvider, IDatabaseProvider? provider = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _db = db;
        _users = users;
        _time = timeProvider;
        _provider = provider;
    }

    /// <inheritdoc />
    public async Task<AccessTokenCreated> CreateAsync(long userId, string name, IReadOnlyList<string>? scopes = null, DateTimeOffset? expiresAt = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (await _users.GetAsync(userId, cancellationToken) is null)
        {
            throw new UserNotFoundException(userId);
        }

        var now = _time.GetUtcNow();
        if (expiresAt is { } expiry && expiry <= now)
        {
            throw new ArgumentException("过期时间必须在将来", nameof(expiresAt));
        }

        var normalizedScopes = scopes?.Where(static s => !string.IsNullOrWhiteSpace(s)).Select(static s => s.Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (normalizedScopes is not null && normalizedScopes.Any(static s => s.Any(char.IsWhiteSpace)))
        {
            throw new ArgumentException("令牌范围项不能包含空白字符", nameof(scopes));
        }

        var serializedScopes = normalizedScopes is null ? null : JsonSerializer.Serialize(normalizedScopes, FieldJsonContext.Default.StringArray);
        for (var attempt = 0; ; attempt++)
        {
            var prefix = RandomNumberGenerator.GetHexString(PrefixLength, lowercase: true);
            var secret = TokenPrefix + prefix + "_" + RandomNumberGenerator.GetHexString(SecretLength, lowercase: true);
            var row = new AccessTokenRecord
            {
                UserId = userId,
                Name = name.Trim(),
                Prefix = prefix,
                Hash = Hash(secret),
                Scopes = serializedScopes,
                ExpiresAt = expiresAt?.UtcDateTime,
                CreatedAt = now.UtcDateTime,
            };
            _db.AccessTokens.Add(row);
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
                _db.Entry(row).State = EntityState.Detached;
                return new AccessTokenCreated(Map(row), secret);
            }
            catch (DbUpdateException ex) when (attempt < 2 && _provider?.IsUniqueViolation(ex) == true)
            {
                _db.Entry(row).State = EntityState.Detached;
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AccessToken>> ListAsync(long userId, CancellationToken cancellationToken = default)
    {
        var rows = await _db.AccessTokens.AsNoTracking().Where(t => t.UserId == userId).OrderByDescending(static t => t.Id).ToListAsync(cancellationToken);
        return [.. rows.Select(Map)];
    }

    /// <inheritdoc />
    public async Task<bool> RevokeAsync(long id, long? userId = null, CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var query = _db.AccessTokens.Where(t => t.Id == id && t.RevokedAt == null);
        if (userId is { } owner)
        {
            query = query.Where(t => t.UserId == owner);
        }

        return await query.ExecuteUpdateAsync(s => s.SetProperty(static t => t.RevokedAt, now), cancellationToken) > 0;
    }

    /// <inheritdoc />
    public async Task<AccessTokenAuthenticated?> AuthenticateAsync(string secret, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(secret) || !secret.StartsWith(TokenPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var body = secret.AsSpan(TokenPrefix.Length);
        var separator = body.IndexOf('_');
        if (separator != PrefixLength || body.Length != PrefixLength + 1 + SecretLength)
        {
            return null;
        }

        var prefix = body[..separator].ToString();
        var row = await _db.AccessTokens.AsNoTracking().SingleOrDefaultAsync(t => t.Prefix == prefix, cancellationToken);
        if (row is null || !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(row.Hash), Convert.FromHexString(Hash(secret))))
        {
            return null;
        }

        var token = Map(row);
        var now = _time.GetUtcNow();
        if (!token.IsActive(now))
        {
            return null;
        }

        var user = await _users.GetAsync(row.UserId, cancellationToken);
        if (user is null || user.IsLockedOut)
        {
            return null;
        }

        // 最后使用时间每分钟最多写一次
        if (row.LastUsedAt is not { } last || now.UtcDateTime - last > TimeSpan.FromMinutes(1))
        {
            var used = now.UtcDateTime;
            await _db.AccessTokens.Where(t => t.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(static t => t.LastUsedAt, used), cancellationToken);
            token = token with { LastUsedAt = now };
        }

        return new AccessTokenAuthenticated(user, token);
    }

    private static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    private static AccessToken Map(AccessTokenRecord row) => new()
    {
        Id = row.Id,
        UserId = row.UserId,
        Name = row.Name,
        Prefix = row.Prefix,
        Scopes = row.Scopes is null ? null : JsonSerializer.Deserialize(row.Scopes, FieldJsonContext.Default.StringArray),
        ExpiresAt = Utc(row.ExpiresAt),
        LastUsedAt = Utc(row.LastUsedAt),
        CreatedAt = Utc(row.CreatedAt)!.Value,
        RevokedAt = Utc(row.RevokedAt),
    };

    private static DateTimeOffset? Utc(DateTime? value) => value is { } v ? new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)) : null;
}

/// <summary><c>Authorization: Bearer np_…</c> 的认证处理器：验证令牌，身份带用户 ID、登录名、令牌 ID 与能力范围声明。</summary>
public sealed class AccessTokenAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    /// <summary>创建处理器。</summary>
    /// <param name="options">选项。</param>
    /// <param name="logger">日志工厂。</param>
    /// <param name="encoder">URL 编码器。</param>
    public AccessTokenAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    /// <inheritdoc />
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var secret = header["Bearer ".Length..].Trim();
        var tokens = Context.RequestServices.GetRequiredService<IAccessTokenService>();
        var authenticated = await tokens.AuthenticateAsync(secret, Context.RequestAborted);
        if (authenticated is null)
        {
            return AuthenticateResult.Fail("令牌无效、已吊销或已过期");
        }

        var claims = new List<Claim>
        {
            new(NetPressClaims.UserId, authenticated.User.Id.ToString(CultureInfo.InvariantCulture)),
            new(NetPressClaims.UserName, authenticated.User.UserName),
            new(NetPressClaims.TokenId, authenticated.Token.Id.ToString(CultureInfo.InvariantCulture)),
        };
        if (authenticated.Token.Scopes is { } scopes)
        {
            claims.Add(new Claim(NetPressClaims.TokenScopes, string.Join(' ', scopes)));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }

    /// <inheritdoc />
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = Microsoft.AspNetCore.Http.StatusCodes.Status401Unauthorized;
        OAuthServices.ApplyChallenge(Context);
        return Task.CompletedTask;
    }
}

/// <summary>每个请求把用户当前的角色从库里读出来加成角色声明（不信 cookie 里的）：模板与钩子里的 <c>IsInRole</c> 立刻反映角色变更。</summary>
public sealed class RoleClaimsTransformation : IClaimsTransformation
{
    internal const string LoadedMarker = "np:roles-loaded";

    private readonly NetPressDbContext _db;

    internal RequestAuthContext? AuthContext { get; set; }

    /// <summary>创建转换。</summary>
    /// <param name="db">核心数据库上下文。</param>
    public RoleClaimsTransformation(NetPressDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        _db = db;
    }

    /// <inheritdoc />
    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Identity is not ClaimsIdentity { IsAuthenticated: true } || principal.HasClaim(static c => c.Type == LoadedMarker) || principal.GetUserId() is not { } userId)
        {
            return principal;
        }

        IReadOnlyList<string> roles = AuthContext is { } authContext
            ? (await authContext.GetAsync(userId)).Roles
            : await _db.UserRoles.AsNoTracking()
                .Where(ur => ur.UserId == userId)
                .Join(_db.Roles.AsNoTracking(), static ur => ur.RoleId, static r => r.Id, static (_, r) => r.Name!)
                .ToListAsync();
        var clone = principal.Clone();
        var identity = (ClaimsIdentity)clone.Identity!;
        foreach (var existing in identity.FindAll(identity.RoleClaimType).ToList())
        {
            identity.RemoveClaim(existing);
        }

        foreach (var role in roles)
        {
            identity.AddClaim(new Claim(identity.RoleClaimType, role));
        }

        identity.AddClaim(new Claim(LoadedMarker, "1"));
        return clone;
    }
}
