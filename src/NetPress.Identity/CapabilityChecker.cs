using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Users;

namespace NetPress.Identity;

/// <summary>
/// <see cref="ICapabilityChecker"/> 的实现：用户的角色与角色的能力每次从库里读（cookie 里的声明可能过时），只算注册表里有的能力；
/// 管理员与系统身份拥有全部已注册的能力；经过 <c>Auth.UserCapabilities</c> 后再按令牌范围收窄。请求内按身份实例缓存。
/// </summary>
public sealed class CapabilityChecker : ICapabilityChecker
{
    private static readonly System.Diagnostics.ActivitySource Activities = new("NetPress.Identity");

    private readonly NetPressDbContext _db;
    private readonly ICapabilityRegistry _registry;
    private readonly IHooks _hooks;
    private readonly Dictionary<ClaimsPrincipal, IReadOnlySet<string>> _cache = new(ReferenceEqualityComparer.Instance);
    private int _cacheVersion;

    internal RequestAuthContext? AuthContext { get; set; }

    /// <summary>创建判定器。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="registry">能力注册表。</param>
    /// <param name="hooks">钩子。</param>
    public CapabilityChecker(NetPressDbContext db, ICapabilityRegistry registry, IHooks hooks)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(hooks);
        _db = db;
        _registry = registry;
        _hooks = hooks;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlySet<string>> CapabilitiesAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var currentVersion = AuthContext?.Version ?? 0;
        if (_cacheVersion != currentVersion)
        {
            _cache.Clear();
            _cacheVersion = currentVersion;
        }
        else if (_cache.TryGetValue(principal, out var cached))
        {
            return cached;
        }

        var set = new HashSet<string>(StringComparer.Ordinal);
        if (principal.IsSystem())
        {
            set.UnionWith(_registry.All.Select(static c => c.Name));
        }
        else if (principal.GetUserId() is { } userId)
        {
            if (AuthContext is { } authContext)
            {
                var snapshot = await authContext.GetAsync(userId, cancellationToken);
                if (snapshot.Exists)
                {
                    if (snapshot.Roles.Contains(CoreRoles.Administrator, StringComparer.Ordinal))
                    {
                        set.UnionWith(_registry.All.Select(static c => c.Name));
                    }
                    else
                    {
                        foreach (var claim in snapshot.CapabilityClaims)
                        {
                            if (_registry.Contains(claim))
                            {
                                set.Add(claim);
                            }
                        }
                    }
                }
            }
            else
            {
                var rows = await (
                    from ur in _db.UserRoles.AsNoTracking()
                    join r in _db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                    join c in _db.RoleClaims.AsNoTracking().Where(static c => c.ClaimType == RoleRecord.CapabilityClaimType && c.ClaimValue != null)
                        on r.Id equals c.RoleId into claims
                    from c in claims.DefaultIfEmpty()
                    where ur.UserId == userId
                    select new { RoleName = r.Name, ClaimValue = c != null ? c.ClaimValue : null })
                    .ToListAsync(cancellationToken);

                if (rows.Any(static x => x.RoleName == CoreRoles.Administrator))
                {
                    set.UnionWith(_registry.All.Select(static c => c.Name));
                }
                else
                {
                    foreach (var row in rows)
                    {
                        if (row.ClaimValue is { } claim && _registry.Contains(claim))
                        {
                            set.Add(claim);
                        }
                    }
                }
            }
        }

        var filtered = _hooks.Apply(AuthHooks.UserCapabilities, (ISet<string>)set, principal);
        var result = new HashSet<string>(filtered, StringComparer.Ordinal);
        // 令牌范围是调用方授权的上限，插件动态授予的能力也受此限制。
        // OAuth 委托身份遵循闭式不变量（Fail-Closed）：缺省或仅含协议范围时业务能力严格为空，绝不回退为全量用户能力。
        var isOAuth = principal.HasClaim(static c => c.Type == NetPressClaims.OAuthClientId);
        if (principal.FindFirst(NetPressClaims.TokenScopes)?.Value is { } scopes)
        {
            var allowed = scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (isOAuth)
            {
                allowed = OAuthScopes.FilterCapabilityScopes(allowed);
            }

            if (allowed.Length == 0)
            {
                result.Clear();
            }
            else
            {
                result.IntersectWith(allowed);
            }
        }
        else if (isOAuth)
        {
            result.Clear();
        }

        _cache[principal] = result;
        return result;
    }

    /// <inheritdoc />
    public async ValueTask<bool> HasAsync(ClaimsPrincipal principal, string capability, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        var owned = await CapabilitiesAsync(principal, cancellationToken);
        return Check(owned, capability);
    }

    /// <inheritdoc />
    public async ValueTask<bool> HasAllAsync(ClaimsPrincipal principal, IReadOnlyList<string> capabilities, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        if (capabilities.Count == 0)
        {
            return true;
        }

        var owned = await CapabilitiesAsync(principal, cancellationToken);
        foreach (var capability in capabilities)
        {
            if (!Check(owned, capability))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Check(IReadOnlySet<string> owned, string capability)
    {
        using var activity = Activities.StartActivity("capability.check");
        var granted = owned.Contains(capability);
        activity?.SetTag("netpress.capability.name", capability);
        activity?.SetTag("netpress.capability.granted", granted ? "allow" : "deny");
        return granted;
    }
}

/// <summary><see cref="ICurrentUser"/> 的实现：有 HTTP 上下文就取 <c>HttpContext.User</c>，否则是系统身份（命令行、任务）。</summary>
public sealed class CurrentUser : ICurrentUser
{
    private readonly IUserDirectory _users;
    private User? _user;
    private bool _loaded;
    private int _loadedVersion;

    internal RequestAuthContext? AuthContext { get; set; }

    /// <summary>创建。</summary>
    /// <param name="accessor">HTTP 上下文访问器。</param>
    /// <param name="users">用户目录。</param>
    public CurrentUser(IHttpContextAccessor accessor, IUserDirectory users)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(users);
        _users = users;
        Principal = accessor.HttpContext?.User ?? NetPressClaims.SystemPrincipal;
    }

    /// <inheritdoc />
    public ClaimsPrincipal Principal { get; }

    /// <inheritdoc />
    public bool IsAuthenticated => Principal.Identity?.IsAuthenticated == true;

    /// <inheritdoc />
    public long? Id => Principal.GetUserId();

    /// <inheritdoc />
    public async ValueTask<User?> GetUserAsync(CancellationToken cancellationToken = default)
    {
        var currentVersion = AuthContext?.Version ?? 0;
        if (!_loaded || _loadedVersion != currentVersion)
        {
            _user = Id is { } id ? await _users.GetAsync(id, cancellationToken) : null;
            _loaded = true;
            _loadedVersion = AuthContext?.Version ?? currentVersion;
        }

        return _user;
    }
}
