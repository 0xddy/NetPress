using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Users;

namespace NetPress.Identity;

/// <summary><see cref="IRoleDirectory"/> 的 Identity 实现：角色在 <c>roles</c>，能力存为 <c>role_claims</c> 里类型为 <see cref="RoleRecord.CapabilityClaimType"/> 的声明。</summary>
public sealed class RoleDirectory : IRoleDirectory
{
    private static readonly Dictionary<string, string> CoreLabels = new(StringComparer.Ordinal)
    {
        [CoreRoles.Administrator] = "管理员",
        [CoreRoles.Editor] = "编辑",
        [CoreRoles.Author] = "作者",
        [CoreRoles.Contributor] = "投稿者",
        [CoreRoles.Subscriber] = "订阅者",
    };

    private static readonly string[] CoreOrder = [.. CoreRoles.All];

    private readonly NetPressDbContext _db;
    private readonly RoleManager<RoleRecord> _roles;
    private readonly ICapabilityRegistry _capabilities;
    private readonly ILogger<RoleDirectory> _logger;
    private bool _ensured;

    internal RequestAuthContext? AuthContext { get; set; }

    /// <summary>创建目录。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="roles">Identity 的角色管理器。</param>
    /// <param name="capabilities">能力注册表。</param>
    /// <param name="logger">日志。</param>
    public RoleDirectory(NetPressDbContext db, RoleManager<RoleRecord> roles, ICapabilityRegistry capabilities, ILogger<RoleDirectory> logger)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(logger);
        _db = db;
        _roles = roles;
        _capabilities = capabilities;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Role>> AllAsync(CancellationToken cancellationToken = default)
    {
        await EnsureCoreRolesAsync(cancellationToken);
        var rows = await _db.Roles.AsNoTracking().ToListAsync(cancellationToken);
        var claims = await CapabilityClaimsAsync([.. rows.Select(static r => r.Id)], cancellationToken);
        return [.. rows.Select(r => Map(r, claims)).OrderBy(static r => Array.IndexOf(CoreOrder, r.Name) is var i && i >= 0 ? i : int.MaxValue).ThenBy(static r => r.Name, StringComparer.Ordinal)];
    }

    /// <inheritdoc />
    public async Task<Role?> FindAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        await EnsureCoreRolesAsync(cancellationToken);
        var row = await _db.Roles.AsNoTracking().SingleOrDefaultAsync(r => r.Name == name, cancellationToken);
        return row is null ? null : Map(row, await CapabilityClaimsAsync([row.Id], cancellationToken));
    }

    /// <inheritdoc />
    public async Task<Role> CreateAsync(string name, string label, IReadOnlyList<string>? capabilities = null, CancellationToken cancellationToken = default)
    {
        if (!RoleNames.IsValid(name))
        {
            throw new ArgumentException($"角色名「{name}」不合法：小写字母开头，只能含小写字母、数字、连字符", nameof(name));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (await _db.Roles.AsNoTracking().AnyAsync(r => r.Name == name, cancellationToken))
        {
            throw new ArgumentException($"角色 {name} 已存在", nameof(name));
        }

        var row = new RoleRecord { Name = name, Label = label.Trim() };
        var result = await _roles.CreateAsync(row);
        if (!result.Succeeded)
        {
            throw new UserException($"创建角色 {name} 失败：{string.Join("；", result.Errors.Select(static e => e.Description))}");
        }

        if (capabilities is { Count: > 0 })
        {
            await AddClaimsAsync(row.Id, [], capabilities, cancellationToken);
        }

        AuthContext?.InvalidateAll();
        IdentityLog.RoleCreated(_logger, name);
        return (await FindAsync(name, cancellationToken))!;
    }

    /// <inheritdoc />
    public async Task<Role> GrantAsync(string role, IReadOnlyList<string> capabilities, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        await EnsureCoreRolesAsync(cancellationToken);
        var row = await _db.Roles.AsNoTracking().SingleOrDefaultAsync(r => r.Name == role, cancellationToken) ?? throw new KeyNotFoundException($"角色 {role} 不存在");
        var existing = (await CapabilityClaimsAsync([row.Id], cancellationToken)).GetValueOrDefault(row.Id) ?? [];
        await AddClaimsAsync(row.Id, existing, capabilities, cancellationToken);
        AuthContext?.InvalidateAll();
        return (await FindAsync(role, cancellationToken))!;
    }

    /// <inheritdoc />
    public async Task<Role> RevokeAsync(string role, IReadOnlyList<string> capabilities, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        await EnsureCoreRolesAsync(cancellationToken);
        var row = await _db.Roles.AsNoTracking().SingleOrDefaultAsync(r => r.Name == role, cancellationToken) ?? throw new KeyNotFoundException($"角色 {role} 不存在");
        var roleId = row.Id;
        var names = capabilities.ToList();
        await _db.RoleClaims.Where(c => c.RoleId == roleId && c.ClaimType == RoleRecord.CapabilityClaimType && names.Contains(c.ClaimValue!)).ExecuteDeleteAsync(cancellationToken);
        AuthContext?.InvalidateAll();
        return (await FindAsync(role, cancellationToken))!;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (CoreRoles.IsCore(name))
        {
            throw new InvalidOperationException($"核心角色 {name} 不能删除");
        }

        var row = await _roles.FindByNameAsync(name);
        if (row is null)
        {
            return false;
        }

        var roleId = row.Id;
        await using var tx = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
        await _db.UserRoles.Where(ur => ur.RoleId == roleId).ExecuteDeleteAsync(cancellationToken);
        var result = await _roles.DeleteAsync(row);
        if (!result.Succeeded)
        {
            throw new UserException($"删除角色 {name} 失败：{string.Join("；", result.Errors.Select(static e => e.Description))}");
        }

        if (tx is not null)
        {
            await tx.CommitAsync(cancellationToken);
        }

        AuthContext?.InvalidateAll();
        return true;
    }

    /// <inheritdoc />
    public async Task EnsureCoreRolesAsync(CancellationToken cancellationToken = default)
    {
        if (_ensured)
        {
            return;
        }

        _ensured = true;   // 先置位：下面的 CreateAsync 会回到 FindAsync
        var existing = await _db.Roles.AsNoTracking().Select(static r => r.Name!).ToListAsync(cancellationToken);
        foreach (var name in CoreRoles.All.Where(n => !existing.Contains(n, StringComparer.Ordinal)))
        {
            var defaults = name == CoreRoles.Administrator
                ? _capabilities.All.Select(static c => c.Name).ToList()
                : _capabilities.All.Where(c => c.DefaultRoles.Contains(name, StringComparer.Ordinal)).Select(static c => c.Name).ToList();
            await CreateAsync(name, CoreLabels[name], defaults, cancellationToken);
        }
    }

    private static Role Map(RoleRecord row, Dictionary<long, List<string>> claims) => new()
    {
        Id = row.Id,
        Name = row.Name ?? "",
        Label = row.Label,
        Capabilities = claims.GetValueOrDefault(row.Id) ?? [],
    };

    private async Task<Dictionary<long, List<string>>> CapabilityClaimsAsync(IReadOnlyList<long> roleIds, CancellationToken cancellationToken)
    {
        var rows = await _db.RoleClaims.AsNoTracking()
            .Where(c => roleIds.Contains(c.RoleId) && c.ClaimType == RoleRecord.CapabilityClaimType && c.ClaimValue != null)
            .Select(static c => new { c.RoleId, c.ClaimValue })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(static r => r.RoleId).ToDictionary(static g => g.Key, static g => g.Select(static r => r.ClaimValue!).Order(StringComparer.Ordinal).ToList());
    }

    private async Task AddClaimsAsync(long roleId, IReadOnlyList<string> existing, IReadOnlyList<string> capabilities, CancellationToken cancellationToken)
    {
        var added = false;
        foreach (var capability in capabilities.Distinct(StringComparer.Ordinal))
        {
            if (!Users.Capabilities.IsValidName(capability))
            {
                throw new ArgumentException($"能力名「{capability}」不合法", nameof(capabilities));
            }

            if (existing.Contains(capability, StringComparer.Ordinal))
            {
                continue;
            }

            _db.RoleClaims.Add(new IdentityRoleClaim<long> { RoleId = roleId, ClaimType = RoleRecord.CapabilityClaimType, ClaimValue = capability });
            added = true;
        }

        if (added)
        {
            await _db.SaveChangesAsync(cancellationToken);
            foreach (var entry in _db.ChangeTracker.Entries<IdentityRoleClaim<long>>().ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }
}
