using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using NetPress.Data;
using NetPress.Data.Entities;

namespace NetPress.Identity;

/// <summary>单次请求内加载的账户安全状态、角色与角色能力事实。</summary>
internal sealed record RequestAuthSnapshot(
    bool Exists,
    string? UserName,
    string? SecurityStamp,
    DateTimeOffset? LockoutEnd,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> CapabilityClaims);

/// <summary>
/// 可选的 Shell 级身份快照短缓存：仅当显式配置 <see cref="NetPressIdentityOptions.AuthCacheSeconds"/> 大于 0 时启用，
/// 默认禁用以保持零撤权窗口；本节点修改用户、安全戳、锁定或角色时在写锁下原子驱逐，读路径保持无锁。
/// </summary>
internal sealed class ShellAuthSnapshotCache : IDisposable
{
    private const int DefaultSizeLimit = 8192;
    private readonly Lock _writeGate = new();
    private readonly TimeSpan _ttl;
    private readonly MemoryCache? _cache;
    private long _roleEpoch;
    private long _writeFence;

    public ShellAuthSnapshotCache(NetPressIdentityOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        var seconds = Math.Clamp(options.AuthCacheSeconds, 0, 300);
        _ttl = TimeSpan.FromSeconds(seconds);
        if (seconds > 0)
        {
            _cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = DefaultSizeLimit, Clock = new CacheClock(time) });
        }
    }

    public bool Enabled => _cache is not null;

    public (long Epoch, long WriteFence) CaptureVersion() => (Volatile.Read(ref _roleEpoch), Volatile.Read(ref _writeFence));

    public bool TryGet(long userId, out RequestAuthSnapshot snapshot)
    {
        if (_cache is not null && _cache.TryGetValue((userId, Volatile.Read(ref _roleEpoch)), out RequestAuthSnapshot? found) && found is not null)
        {
            snapshot = found;
            return true;
        }

        snapshot = null!;
        return false;
    }

    public void Set(long userId, (long Epoch, long WriteFence) versionAtRead, RequestAuthSnapshot snapshot)
    {
        if (_cache is null)
        {
            return;
        }

        lock (_writeGate)
        {
            if (versionAtRead.Epoch != _roleEpoch || versionAtRead.WriteFence != _writeFence)
            {
                return;
            }

            _cache.Set((userId, versionAtRead.Epoch), snapshot, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = _ttl,
                Size = 1,
            });
        }
    }

    public void InvalidateUser(long userId)
    {
        if (_cache is null)
        {
            return;
        }

        lock (_writeGate)
        {
            Volatile.Write(ref _writeFence, _writeFence + 1);
            _cache.Remove((userId, _roleEpoch));
        }
    }

    public void InvalidateAll()
    {
        if (_cache is null)
        {
            return;
        }

        lock (_writeGate)
        {
            Volatile.Write(ref _writeFence, _writeFence + 1);
            Volatile.Write(ref _roleEpoch, _roleEpoch + 1);
        }
    }

    public void Dispose() => _cache?.Dispose();

    private sealed class CacheClock(TimeProvider time) : ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }
}

/// <summary>
/// 拦截通过 <see cref="UserManager{TUser}"/> 直接进行的账户更新与删除（含后台「注销其他会话」换安全戳、失败登录触发自动锁定、密码重置等），
/// 自动同步驱逐 <see cref="RequestAuthContext"/> 与 <see cref="ShellAuthSnapshotCache"/>。
/// </summary>
internal sealed class AuthInvalidatingUserStore(
    NetPressDbContext context,
    RequestAuthContext authContext,
    IdentityErrorDescriber? describer = null) : UserStore<UserRecord, RoleRecord, NetPressDbContext, long>(context, describer)
{
    public override async Task<IdentityResult> UpdateAsync(UserRecord user, CancellationToken cancellationToken = default)
    {
        var result = await base.UpdateAsync(user, cancellationToken);
        if (result.Succeeded)
        {
            authContext.Invalidate(user.Id);
        }

        return result;
    }

    public override async Task<IdentityResult> DeleteAsync(UserRecord user, CancellationToken cancellationToken = default)
    {
        var result = await base.DeleteAsync(user, cancellationToken);
        if (result.Succeeded)
        {
            authContext.Invalidate(user.Id);
        }

        return result;
    }
}

/// <summary>
/// 请求作用域的鉴权事实缓存：把同一 HTTP 请求中 Cookie 安全戳校验、角色声明转换与能力判定合并为一次主库 <c>AsNoTracking</c> 投影查询；
/// 默认不跨请求缓存以保证零撤权窗口，显式配置 <c>Identity:AuthCacheSeconds</c> 时复用 <see cref="ShellAuthSnapshotCache"/>。
/// </summary>
internal sealed class RequestAuthContext(NetPressDbContext db, ShellAuthSnapshotCache? shellCache = null)
{
    private readonly Dictionary<long, RequestAuthSnapshot> _snapshots = [];
    private int _version;

    /// <summary>本请求内失效代数：请求内修改用户或角色后递增，驱动依赖方同步刷新。</summary>
    public int Version => _version;

    /// <summary>读取指定用户在本次请求内的鉴权事实；同请求重复访问直接复用。</summary>
    public async ValueTask<RequestAuthSnapshot> GetAsync(long userId, CancellationToken cancellationToken = default)
    {
        if (_snapshots.TryGetValue(userId, out var cached))
        {
            return cached;
        }

        var inTransaction = db.Database.CurrentTransaction is not null;
        if (!inTransaction && shellCache is { Enabled: true } && shellCache.TryGet(userId, out var shared))
        {
            _snapshots[userId] = shared;
            return shared;
        }

        var requestVersionAtRead = _version;
        var versionAtRead = shellCache?.CaptureVersion() ?? default;

        // 单条主库投影查询一次取回账户安全状态、角色名与角色能力声明，覆盖 Cookie 校验、角色转换与能力检查。
        var row = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.UserName,
                u.SecurityStamp,
                u.LockoutEnd,
                Roles = (
                    from ur in db.UserRoles.AsNoTracking()
                    join r in db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                    join c in db.RoleClaims.AsNoTracking().Where(static c => c.ClaimType == RoleRecord.CapabilityClaimType && c.ClaimValue != null)
                        on r.Id equals c.RoleId into claims
                    from c in claims.DefaultIfEmpty()
                    where ur.UserId == u.Id
                    select new
                    {
                        RoleName = r.Name,
                        ClaimValue = c != null ? c.ClaimValue : null,
                    }).ToList(),
            })
            .SingleOrDefaultAsync(cancellationToken);

        RequestAuthSnapshot snapshot;
        if (row is null)
        {
            snapshot = new RequestAuthSnapshot(false, null, null, null, [], []);
        }
        else
        {
            var roleSet = new HashSet<string>(StringComparer.Ordinal);
            var claimSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in row.Roles)
            {
                if (entry.RoleName is { Length: > 0 } roleName)
                {
                    roleSet.Add(roleName);
                }

                if (entry.ClaimValue is { Length: > 0 } claimValue)
                {
                    claimSet.Add(claimValue);
                }
            }

            snapshot = new RequestAuthSnapshot(
                true,
                row.UserName,
                row.SecurityStamp,
                row.LockoutEnd,
                [.. roleSet],
                [.. claimSet]);
        }

        if (_version == requestVersionAtRead)
        {
            _snapshots[userId] = snapshot;
            if (!inTransaction && db.Database.CurrentTransaction is null)
            {
                shellCache?.Set(userId, versionAtRead, snapshot);
            }
        }

        return snapshot;
    }

    /// <summary>清除本次请求与可选 Shell 缓存中某个用户的事实（用于改密、换安全戳、改角色、删人或锁定变更后）。</summary>
    public void Invalidate(long userId)
    {
        _snapshots.Remove(userId);
        shellCache?.InvalidateUser(userId);
        _version++;
    }

    /// <summary>清除本次请求与可选 Shell 缓存中全部用户的事实（用于角色或角色能力变更后）。</summary>
    public void InvalidateAll()
    {
        _snapshots.Clear();
        shellCache?.InvalidateAll();
        _version++;
    }
}
