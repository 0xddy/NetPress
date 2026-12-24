using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Users;

namespace NetPress.Identity;

/// <summary>
/// <see cref="IUserDirectory"/> 的 Identity 实现：账户经 <see cref="UserManager{TUser}"/>（密码哈希、登录名 / 邮箱 / 密码校验），
/// 资料在 <c>user_profiles</c>，角色经 Identity 的用户角色表。请求作用域。
/// </summary>
public sealed partial class UserDirectory : IUserDirectory
{
    private const string FallbackSlug = "user";
    private const string RecoveryProvider = "NetPress.Recovery";
    private const string RecoveryTokenName = "PasswordReset";
    private static readonly string DummyPasswordHash = new PasswordHasher<UserRecord>().HashPassword(new UserRecord(), "netpress-dummy-timing-guard");

    private readonly NetPressDbContext _db;
    private readonly UserManager<UserRecord> _users;
    private readonly IRoleDirectory _roles;
    private readonly ISlugGenerator _slugs;
    private readonly IHooks _hooks;
    private readonly TimeProvider _time;
    private readonly ILogger<UserDirectory> _logger;
    private readonly PasswordHashVerifierRegistry? _passwordVerifiers;

    internal RequestAuthContext? AuthContext { get; set; }

    /// <summary>创建目录。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="users">Identity 的用户管理器。</param>
    /// <param name="roles">角色目录。</param>
    /// <param name="slugs">slug 生成器。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="logger">日志。</param>
    /// <param name="passwordVerifiers">外部历史密码校验注册表（可选）。</param>
    public UserDirectory(NetPressDbContext db, UserManager<UserRecord> users, IRoleDirectory roles, ISlugGenerator slugs, IHooks hooks, TimeProvider timeProvider, ILogger<UserDirectory> logger, IPasswordHashVerifierRegistry? passwordVerifiers = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(slugs);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _db = db;
        _users = users;
        _roles = roles;
        _slugs = slugs;
        _hooks = hooks;
        _time = timeProvider;
        _logger = logger;
        _passwordVerifiers = PasswordHashVerifierRegistry.Unwrap(passwordVerifiers);
    }

    /// <inheritdoc />
    public async Task<UserSaveResult> SaveAsync(UserDraft draft, string? password = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        await _roles.EnsureCoreRolesAsync(cancellationToken);

        UserRecord? account = null;
        UserProfileRecord? profile = null;
        User? before = null;
        if (draft.Id is { } id)
        {
            account = await _users.FindByIdAsync(id.ToString(CultureInfo.InvariantCulture)) ?? throw new UserNotFoundException(id);
            profile = await _db.UserProfiles.SingleOrDefaultAsync(p => p.UserId == id, cancellationToken) ?? throw new UserNotFoundException(id);
            if (profile.Version != draft.Version)
            {
                throw new UserConflictException($"用户 {id} 的资料已被别人修改（草稿里的版本号 {draft.Version} 已过时），请重新读取后再改");
            }

            before = await MapAsync(account, profile, cancellationToken);
        }

        var errors = new List<string>();
        var userName = draft.UserName.Trim();
        var email = draft.Email.Trim();
        if (userName.Length == 0)
        {
            errors.Add("登录名不能为空");
        }
        else if (userName.Any(char.IsWhiteSpace) || userName.Length > 100)
        {
            errors.Add("登录名不能含空白，最长 100 个字符");
        }

        if (email.Length == 0 || !MailAddress.TryCreate(email, out var address) || address.Address != email)
        {
            errors.Add("邮箱不合法");
        }

        if (before is null && string.IsNullOrEmpty(password))
        {
            errors.Add("新用户必须设置密码");
        }

        var displayName = string.IsNullOrWhiteSpace(draft.DisplayName) ? userName : draft.DisplayName.Trim();
        var slug = draft.Slug?.Trim();
        if (string.IsNullOrEmpty(slug))
        {
            slug = before?.Slug ?? _slugs.Generate(displayName);
            if (slug.Length == 0)
            {
                slug = FallbackSlug;
            }
        }

        if (!Slugs.IsValid(slug))
        {
            errors.Add($"slug「{slug}」不合法：不能为空，不能含空白、斜杠、?、#、%");
        }

        var rolesSpecified = draft.Roles is not null;
        var roles = rolesSpecified ? [.. draft.Roles!.Distinct(StringComparer.Ordinal)] : (before?.Roles ?? [CoreRoles.Subscriber]);
        foreach (var role in roles)
        {
            if (await _roles.FindAsync(role, cancellationToken) is null)
            {
                errors.Add($"角色 {role} 不存在");
            }
        }

        if (!WebsiteUrl.TryNormalize(draft.Website, out var website, out var websiteError))
        {
            errors.Add(websiteError!);
        }

        if (errors.Count > 0)
        {
            return UserSaveResult.Rejected(errors);
        }

        draft = draft with
        {
            UserName = userName,
            Email = email,
            DisplayName = displayName,
            Slug = await EnsureUniqueSlugAsync(slug!, draft.Id, cancellationToken),
            Bio = string.IsNullOrWhiteSpace(draft.Bio) ? null : draft.Bio.Trim(),
            Website = website,
            Roles = roles,
        };

        var saving = new UserSaving(draft, before);
        await _hooks.DoAsync(UserHooks.Saving, saving, cancellationToken);
        if (saving.IsVetoed)
        {
            return UserSaveResult.Rejected(saving.VetoReasons);
        }

        var hookChangedRoles = saving.Draft.Roles is not null
            && !saving.Draft.Roles.OrderBy(static r => r, StringComparer.Ordinal).SequenceEqual(roles.OrderBy(static r => r, StringComparer.Ordinal), StringComparer.Ordinal);
        var applyRoles = before is null || rolesSpecified || hookChangedRoles;
        draft = saving.Draft;
        await using (var tx = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null)
        {
            if (account is null)
            {
                account = new UserRecord { UserName = draft.UserName, Email = draft.Email };
                var created = await _users.CreateAsync(account, password!);
                if (!created.Succeeded)
                {
                    _db.ChangeTracker.Clear();
                    return UserSaveResult.Rejected([.. created.Errors.Select(static e => e.Description)]);
                }

                profile = new UserProfileRecord { UserId = account.Id, DisplayName = draft.DisplayName!, Slug = draft.Slug!, Fields = SerializeFields(draft.Fields) };
                _db.UserProfiles.Add(profile);
            }
            else
            {
                if (!string.Equals(account.UserName, draft.UserName, StringComparison.Ordinal) || !string.Equals(account.Email, draft.Email, StringComparison.Ordinal))
                {
                    account.UserName = draft.UserName;
                    account.Email = draft.Email;
                    var updated = await _users.UpdateAsync(account);
                    if (!updated.Succeeded)
                    {
                        _db.ChangeTracker.Clear();
                        return UserSaveResult.Rejected([.. updated.Errors.Select(static e => e.Description)]);
                    }
                }

                profile!.DisplayName = draft.DisplayName!;
                profile.Slug = draft.Slug!;
                profile.Fields = SerializeFields(draft.Fields);
            }

            profile.Bio = draft.Bio;
            profile.Website = draft.Website;
            profile.AvatarMediaId = draft.AvatarMediaId;
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                _db.ChangeTracker.Clear();
                throw new UserConflictException($"用户 {account.Id} 的资料已被别人修改，请重新读取后再改", ex);
            }

            if (applyRoles)
            {
                var liveRoles = before is null ? [] : (await RolesForAsync([account.Id], cancellationToken)).GetValueOrDefault(account.Id) ?? [];
                var roleErrors = await ApplyRolesAsync(account, liveRoles, draft.Roles!, cancellationToken);
                if (roleErrors.Count > 0)
                {
                    _db.ChangeTracker.Clear();
                    return UserSaveResult.Rejected(roleErrors);
                }
            }

            if (tx is not null)
            {
                await tx.CommitAsync(cancellationToken);
            }
        }

        var user = await MapAsync(account, profile, cancellationToken);
        AuthContext?.Invalidate(user.Id);
        await _db.AfterSaveAsync(async token =>
        {
            if (before is null)
            {
                var roleList = string.Join(",", user.Roles);
                IdentityLog.UserCreated(_logger, user.Id, user.UserName, roleList);
            }
            else
            {
                IdentityLog.UserUpdated(_logger, user.Id);
            }

            await _hooks.DoAsync(UserHooks.Saved, new UserSaved(user, before, before is null), token);
            if (before is not null && !before.Roles.SequenceEqual(user.Roles))
            {
                await _hooks.DoAsync(UserHooks.RolesChanged, new UserRolesChanged(user, before.Roles), token);
            }
        }, cancellationToken);

        return UserSaveResult.Saved(user);
    }

    /// <inheritdoc />
    public async Task<User?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        var all = await ForIdsAsync([id], cancellationToken);
        return all.GetValueOrDefault(id);
    }

    /// <inheritdoc />
    public async Task<User?> FindByNameAsync(string userName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        var normalized = _users.NormalizeName(userName.Trim());
        var id = await _db.Users.AsNoTracking().Where(u => u.NormalizedUserName == normalized).Select(static u => (long?)u.Id).FirstOrDefaultAsync(cancellationToken);
        return id is { } found ? await GetAsync(found, cancellationToken) : null;
    }

    /// <inheritdoc />
    public async Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        var normalized = _users.NormalizeEmail(email.Trim());
        var id = await _db.Users.AsNoTracking().Where(u => u.NormalizedEmail == normalized).Select(static u => (long?)u.Id).FirstOrDefaultAsync(cancellationToken);
        return id is { } found ? await GetAsync(found, cancellationToken) : null;
    }

    /// <inheritdoc />
    public async Task<User?> FindBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        var id = await _db.UserProfiles.AsNoTracking().Where(p => p.Slug == slug).Select(static p => (long?)p.UserId).FirstOrDefaultAsync(cancellationToken);
        return id is { } found ? await GetAsync(found, cancellationToken) : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<long, User>> ForIdsAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new Dictionary<long, User>();
        if (ids.Count == 0)
        {
            return result;
        }

        var rows = await _db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Join(_db.UserProfiles.AsNoTracking(), static u => u.Id, static p => p.UserId, static (u, p) => new { Account = u, Profile = p })
            .ToListAsync(cancellationToken);
        var roles = await RolesForAsync([.. rows.Select(static r => r.Account.Id)], cancellationToken);
        foreach (var row in rows)
        {
            result[row.Account.Id] = Map(row.Account, row.Profile, roles.GetValueOrDefault(row.Account.Id) ?? []);
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<UserSaveResult> SetRolesAsync(long id, IReadOnlyList<string> roles, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roles);
        await _roles.EnsureCoreRolesAsync(cancellationToken);
        var account = await _users.FindByIdAsync(id.ToString(CultureInfo.InvariantCulture)) ?? throw new UserNotFoundException(id);
        var before = await GetAsync(id, cancellationToken) ?? throw new UserNotFoundException(id);
        var distinct = roles.Distinct(StringComparer.Ordinal).ToList();
        var errors = new List<string>();
        foreach (var role in distinct)
        {
            if (await _roles.FindAsync(role, cancellationToken) is null)
            {
                errors.Add($"角色 {role} 不存在");
            }
        }

        if (errors.Count > 0)
        {
            return UserSaveResult.Rejected(errors);
        }

        errors = await ApplyRolesAsync(account, before.Roles, distinct, cancellationToken);
        if (errors.Count > 0)
        {
            return UserSaveResult.Rejected(errors);
        }

        AuthContext?.Invalidate(id);
        var user = (await GetAsync(id, cancellationToken))!;
        if (!before.Roles.SequenceEqual(user.Roles))
        {
            await _hooks.DoAsync(UserHooks.RolesChanged, new UserRolesChanged(user, before.Roles), cancellationToken);
        }

        return UserSaveResult.Saved(user);
    }

    /// <inheritdoc />
    public async Task<UserSaveResult> SetPasswordAsync(long id, string password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(password);
        var account = await _users.FindByIdAsync(id.ToString(CultureInfo.InvariantCulture)) ?? throw new UserNotFoundException(id);
        var errors = new List<string>();
        foreach (var validator in _users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(_users, account, password);
            if (!result.Succeeded)
            {
                errors.AddRange(result.Errors.Select(static e => e.Description));
            }
        }

        if (errors.Count > 0)
        {
            return UserSaveResult.Rejected(errors);
        }

        var previousHash = account.PasswordHash;
        account.PasswordHash = _users.PasswordHasher.HashPassword(account, password);
        await using (var tx = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null)
        {
            var stamped = await _users.UpdateSecurityStampAsync(account);
            if (!stamped.Succeeded)
            {
                account.PasswordHash = previousHash;
                return UserSaveResult.Rejected([.. stamped.Errors.Select(static e => e.Description)]);
            }

            await RevokeAccessTokensAsync(id, cancellationToken);
            if (tx is not null)
            {
                await tx.CommitAsync(cancellationToken);
            }
        }

        AuthContext?.Invalidate(id);
        var user = (await GetAsync(id, cancellationToken))!;
        await _hooks.DoAsync(UserHooks.PasswordChanged, new UserPasswordChanged(user, ByReset: false), cancellationToken);
        return UserSaveResult.Saved(user);
    }

    /// <inheritdoc />
    public async Task<string?> CreatePasswordResetTokenAsync(long id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var account = await _users.FindByIdAsync(id.ToString(CultureInfo.InvariantCulture));
        if (account is null)
            return null;

        var token = await _users.GeneratePasswordResetTokenAsync(account);
        // 新的找回请求替代旧链接，不改变已登录会话的安全戳。
        var saved = await _users.SetAuthenticationTokenAsync(account, RecoveryProvider, RecoveryTokenName, ResetDigest(token));
        return saved.Succeeded ? token : null;
    }

    /// <inheritdoc />
    public async Task<bool> VerifyPasswordResetTokenAsync(long id, string token, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (id <= 0 || string.IsNullOrWhiteSpace(token))
            return false;

        var account = await _users.FindByIdAsync(id.ToString(CultureInfo.InvariantCulture));
        return account is not null && await MatchesCurrentResetAsync(account, token)
            && await _users.VerifyUserTokenAsync(account, _users.Options.Tokens.PasswordResetTokenProvider, UserManager<UserRecord>.ResetPasswordTokenPurpose, token);
    }

    /// <inheritdoc />
    public async Task<UserSaveResult> ResetPasswordAsync(long id, string token, string password, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentNullException.ThrowIfNull(password);
        var account = await _users.FindByIdAsync(id.ToString(CultureInfo.InvariantCulture));
        if (account is null || !await MatchesCurrentResetAsync(account, token))
        {
            return UserSaveResult.Rejected(["这个链接已失效。"]);
        }

        await using (var tx = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null)
        {
            // Identity 的 ResetPasswordAsync 自己验令牌、跑密码校验器、改哈希并更新安全戳（所有会话失效）
            var result = await _users.ResetPasswordAsync(account, token, password);
            if (!result.Succeeded)
            {
                var messages = result.Errors.Select(static e => e.Code == "InvalidToken" ? "这个链接已失效，重新申请一次。" : e.Description).Distinct(StringComparer.Ordinal).ToList();
                return UserSaveResult.Rejected(messages);
            }

            await RevokeAccessTokensAsync(id, cancellationToken);
            if (tx is not null)
            {
                await tx.CommitAsync(cancellationToken);
            }
        }

        AuthContext?.Invalidate(id);
        var user = (await GetAsync(id, cancellationToken))!;
        await _hooks.DoAsync(UserHooks.PasswordChanged, new UserPasswordChanged(user, ByReset: true), cancellationToken);
        return UserSaveResult.Saved(user);
    }

    private async Task<bool> MatchesCurrentResetAsync(UserRecord account, string token)
    {
        // 升级前签发的链接仍由 Identity 验证，直到过期或同一账户申请新链接。
        var digest = await _users.GetAuthenticationTokenAsync(account, RecoveryProvider, RecoveryTokenName);
        return digest is null || string.Equals(digest, ResetDigest(token), StringComparison.Ordinal);
    }

    private static string ResetDigest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <inheritdoc />
    public async Task<User?> CheckPasswordAsync(string userNameOrEmail, string password, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userNameOrEmail);
        ArgumentNullException.ThrowIfNull(password);
        var trimmed = userNameOrEmail.Trim();
        var normalizedName = _users.NormalizeName(trimmed);
        var normalizedEmail = trimmed.Contains('@', StringComparison.Ordinal) ? _users.NormalizeEmail(trimmed) : null;
        var wasTracked = _db.Users.Local.Any(u =>
            string.Equals(u.NormalizedUserName, normalizedName, StringComparison.Ordinal)
            || (normalizedEmail is not null && string.Equals(u.NormalizedEmail, normalizedEmail, StringComparison.Ordinal)));
        var account = await _users.FindByNameAsync(trimmed)
            ?? (normalizedEmail is not null ? await _users.FindByEmailAsync(trimmed) : null);
        if (account is not null && wasTracked)
        {
            var entry = _db.Entry(account);
            if (entry.State == EntityState.Unchanged)
            {
                await entry.ReloadAsync(cancellationToken);
                if (entry.State == EntityState.Detached)
                {
                    account = null;
                }
            }
        }

        if (account is null || UserLockout.IsActive(account.LockoutEnd, _time.GetUtcNow()))
        {
            _ = _users.PasswordHasher.VerifyHashedPassword(account ?? new UserRecord(), DummyPasswordHash, password);
            return null;
        }

        var verified = VerifyPassword(account, password);
        if (verified == PasswordVerificationResult.Failed)
        {
            var failed = await _users.AccessFailedAsync(account);
            if (!failed.Succeeded)
            {
                IdentityLog.PasswordCheckStateUpdateFailed(_logger, account.Id, "AccessFailed", string.Join("；", failed.Errors.Select(static e => e.Description)));
                DetachIfTracked(account);
            }

            return null;
        }

        var resetAccessFailed = true;
        if (verified == PasswordVerificationResult.SuccessRehashNeeded)
        {
            account.PasswordHash = _users.PasswordHasher.HashPassword(account, password);
            var rehashed = await _users.UpdateAsync(account);
            if (!rehashed.Succeeded)
            {
                IdentityLog.PasswordCheckStateUpdateFailed(_logger, account.Id, "RehashPassword", string.Join("；", rehashed.Errors.Select(static e => e.Description)));
                DetachIfTracked(account);
                resetAccessFailed = false;
            }
        }

        if (resetAccessFailed)
        {
            var reset = await _users.ResetAccessFailedCountAsync(account);
            if (!reset.Succeeded)
            {
                IdentityLog.PasswordCheckStateUpdateFailed(_logger, account.Id, "ResetAccessFailedCount", string.Join("；", reset.Errors.Select(static e => e.Description)));
                DetachIfTracked(account);
            }
        }

        return await GetAsync(account.Id, cancellationToken);
    }

    private PasswordVerificationResult VerifyPassword(UserRecord account, string password)
    {
        if (string.IsNullOrEmpty(account.PasswordHash))
        {
            _ = _users.PasswordHasher.VerifyHashedPassword(account, DummyPasswordHash, password);
            return PasswordVerificationResult.Failed;
        }

        if (_passwordVerifiers is not null && _passwordVerifiers.TryFind(account.PasswordHash, out var prefix, out var verify))
        {
            try
            {
                return verify(account.PasswordHash, password)
                    ? PasswordVerificationResult.SuccessRehashNeeded
                    : PasswordVerificationResult.Failed;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                IdentityLog.ExternalPasswordVerifierFailed(_logger, account.Id, prefix, ex.GetType().Name);
                return PasswordVerificationResult.Failed;
            }
        }

        try
        {
            return _users.PasswordHasher.VerifyHashedPassword(account, account.PasswordHash, password);
        }
        catch (FormatException)
        {
            _ = _users.PasswordHasher.VerifyHashedPassword(account, DummyPasswordHash, password);
            return PasswordVerificationResult.Failed;
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(long id, long? reassignTo = null, CancellationToken cancellationToken = default)
    {
        var account = await _users.FindByIdAsync(id.ToString(CultureInfo.InvariantCulture));
        if (account is null)
        {
            return false;
        }

        if (reassignTo is { } target && (target == id || !await _db.Users.AsNoTracking().AnyAsync(u => u.Id == target, cancellationToken)))
        {
            throw new UserNotFoundException(target);
        }

        var before = (await GetAsync(id, cancellationToken))!;
        var subject = id.ToString(CultureInfo.InvariantCulture);
        await using (var tx = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null)
        {
            await _db.Contents.Where(c => c.AuthorId == id).ExecuteUpdateAsync(s => s.SetProperty(static c => c.AuthorId, reassignTo), cancellationToken);
            await _db.ContentRevisions.Where(r => r.AuthorId == id).ExecuteUpdateAsync(s => s.SetProperty(static r => r.AuthorId, reassignTo), cancellationToken);
            // 先删 oauth_tokens 再删 oauth_authorizations，满足三库外键约束并与删除用户在同事务内原子提交。
            await _db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreToken<long>>()
                .Where(token => token.Subject == subject)
                .ExecuteDeleteAsync(cancellationToken);
            var authorizationIds = await _db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreAuthorization<long>>()
                .AsNoTracking()
                .Where(authorization => authorization.Subject == subject)
                .Select(static authorization => authorization.Id)
                .ToListAsync(cancellationToken);
            if (authorizationIds.Count > 0)
            {
                // 直接按外键列分批删除，兼顾 SQLite/PG/MySQL（避免导航属性连接在 MySQL 8.x 触发 Error 1093）。
                foreach (var chunk in authorizationIds.Chunk(500))
                {
                    var authorizationKeys = chunk.Select(static id => (long?)id).ToList();
                    await _db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreToken<long>>()
                        .Where(token => authorizationKeys.Contains(EF.Property<long?>(token, "AuthorizationId")))
                        .ExecuteDeleteAsync(cancellationToken);
                    await _db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreAuthorization<long>>()
                        .Where(authorization => chunk.Contains(authorization.Id))
                        .ExecuteDeleteAsync(cancellationToken);
                }
            }

            var result = await _users.DeleteAsync(account);
            if (!result.Succeeded)
            {
                throw new UserException($"删除用户 {id} 失败：{string.Join("；", result.Errors.Select(static e => e.Description))}");
            }

            if (tx is not null)
            {
                await tx.CommitAsync(cancellationToken);
            }
        }

        AuthContext?.Invalidate(id);
        var targetText = reassignTo?.ToString(CultureInfo.InvariantCulture) ?? "（无）";
        IdentityLog.UserDeleted(_logger, id, before.UserName, targetText);
        await _hooks.DoAsync(UserHooks.Deleted, new UserDeleted(before, reassignTo), cancellationToken);
        return true;
    }

    private Task<int> RevokeAccessTokensAsync(long userId, CancellationToken cancellationToken)
    {
        var revokedAt = _time.GetUtcNow().UtcDateTime;
        return _db.AccessTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(static t => t.RevokedAt, revokedAt), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> LockAsync(long id, DateTimeOffset? until = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var effectiveUntil = UserLockout.NormalizeUntil(until, _time.GetUtcNow());
        EnsureSupportedTransactionScope();

        return await _db.SaveBatchAsync(async ct =>
        {
            var account = await LoadFreshAccountAsync(id, ct);
            if (account is null)
            {
                return (false, false);
            }

            var now = _time.GetUtcNow();
            var currentEnd = account.LockoutEnd?.ToUniversalTime();
            if (account.LockoutEnabled && currentEnd == effectiveUntil)
            {
                return (false, true);
            }

            var previousLockoutEnd = UserLockout.ActiveEnd(account.LockoutEnd, now);
            var endChanged = currentEnd != effectiveUntil;
            account.LockoutEnabled = true;
            account.LockoutEnd = effectiveUntil;

            await PersistLockoutUpdateAsync(account, "锁定", ct);
            AuthContext?.Invalidate(id);

            var updated = await GetAsync(id, ct) ?? throw new UserNotFoundException(id);
            await _db.AfterSaveAsync(async token =>
            {
                AuthContext?.Invalidate(id);
                IdentityLog.UserLocked(_logger, id, updated.LockoutEnd ?? effectiveUntil);
                if (endChanged)
                {
                    await _hooks.DoAsync(UserHooks.LockoutChanged, new UserLockoutChanged(updated, previousLockoutEnd, updated.LockoutEnd), token);
                }
            }, ct);

            return (true, true);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> UnlockAsync(long id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureSupportedTransactionScope();

        return await _db.SaveBatchAsync(async ct =>
        {
            var account = await LoadFreshAccountAsync(id, ct);
            if (account is null)
            {
                return (false, false);
            }

            var hadLockoutEnd = account.LockoutEnd is not null;
            if (!hadLockoutEnd && account.AccessFailedCount == 0)
            {
                return (false, true);
            }

            var previousLockoutEnd = UserLockout.ActiveEnd(account.LockoutEnd, _time.GetUtcNow());

            // 锁定有两处来源：连续输错密码（LockoutEnd + AccessFailedCount）与管理员禁用（只有 LockoutEnd），两处一起清；保留原有 LockoutEnabled 开关
            account.LockoutEnd = null;
            account.AccessFailedCount = 0;

            await PersistLockoutUpdateAsync(account, "解锁", ct);
            AuthContext?.Invalidate(id);

            if (hadLockoutEnd)
            {
                var updated = await GetAsync(id, ct) ?? throw new UserNotFoundException(id);
                await _db.AfterSaveAsync(async token =>
                {
                    AuthContext?.Invalidate(id);
                    IdentityLog.UserUnlocked(_logger, id);
                    await _hooks.DoAsync(UserHooks.LockoutChanged, new UserLockoutChanged(updated, previousLockoutEnd, null), token);
                }, ct);
            }
            else
            {
                await _db.AfterSaveAsync(token =>
                {
                    AuthContext?.Invalidate(id);
                    return Task.CompletedTask;
                }, ct);
            }

            return (true, true);
        }, cancellationToken);
    }

    private void EnsureSupportedTransactionScope()
    {
        if (_db.Database.CurrentTransaction is not null && !_db.IsInSaveBatch)
        {
            throw new InvalidOperationException("在外部手动开启的事务中修改账户锁定状态必须通过 NetPressDbContext.SaveBatchAsync 托管，以保证提交后正确驱逐认证缓存并触发钩子。");
        }
    }

    private async Task<UserRecord?> LoadFreshAccountAsync(long id, CancellationToken cancellationToken)
    {
        var tracked = _db.Users.Local.FirstOrDefault(u => u.Id == id);
        if (tracked is not null)
        {
            var entry = _db.Entry(tracked);
            if (entry.State == EntityState.Unchanged)
            {
                await entry.ReloadAsync(cancellationToken);
                return entry.State == EntityState.Detached ? null : tracked;
            }

            return tracked;
        }

        return await _db.Users.SingleOrDefaultAsync(u => u.Id == id, cancellationToken);
    }

    private async Task PersistLockoutUpdateAsync(UserRecord account, string action, CancellationToken cancellationToken)
    {
        var result = _users is NetPressUserManager managed
            ? await managed.UpdateLockoutStoreAsync(account, cancellationToken)
            : await _users.UpdateAsync(account);
        if (result.Succeeded)
        {
            return;
        }

        DetachIfTracked(account);

        var details = string.Join("；", result.Errors.Select(static e => e.Description));
        if (result.Errors.Any(e => string.Equals(e.Code, _users.ErrorDescriber.ConcurrencyFailure().Code, StringComparison.Ordinal)))
        {
            throw new UserConflictException($"{action}用户 {account.Id} 时发生并发冲突：{details}");
        }

        throw new UserException($"{action}用户 {account.Id} 失败：{details}");
    }

    private void DetachIfTracked(UserRecord account)
    {
        var entry = _db.Entry(account);
        if (entry.State != EntityState.Detached)
        {
            entry.State = EntityState.Detached;
        }
    }

    private User Map(UserRecord account, UserProfileRecord profile, IReadOnlyList<string> roles)
    {
        var activeLockoutEnd = UserLockout.ActiveEnd(account.LockoutEnd, _time.GetUtcNow());
        return new()
        {
            Id = account.Id,
            UserName = account.UserName ?? "",
            Email = account.Email ?? "",
            DisplayName = profile.DisplayName,
            Slug = profile.Slug,
            Bio = profile.Bio,
            Website = profile.Website,
            AvatarMediaId = profile.AvatarMediaId,
            Fields = DeserializeFields(profile.Fields),
            Roles = roles,
            IsLockedOut = activeLockoutEnd.HasValue,
            LockoutEnd = activeLockoutEnd,
            CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(profile.CreatedAt, DateTimeKind.Utc)),
            UpdatedAt = new DateTimeOffset(DateTime.SpecifyKind(profile.UpdatedAt, DateTimeKind.Utc)),
            LastLoginAt = profile.LastLoginAt is { } lastLoginAt ? new DateTimeOffset(DateTime.SpecifyKind(lastLoginAt, DateTimeKind.Utc)) : null,
            LastLoginIp = profile.LastLoginIp,
            Version = profile.Version,
        };
    }

    private static string SerializeFields(IReadOnlyDictionary<string, JsonElement> fields) =>
        fields.Count == 0 ? "{}" : JsonSerializer.Serialize(new Dictionary<string, JsonElement>(fields), BlockTreeJsonContext.Default.DictionaryStringJsonElement);

    private static Dictionary<string, JsonElement> DeserializeFields(string json) =>
        string.IsNullOrWhiteSpace(json) || json == "{}"
            ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize(json, BlockTreeJsonContext.Default.DictionaryStringJsonElement) ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    private async Task<User> MapAsync(UserRecord account, UserProfileRecord profile, CancellationToken cancellationToken)
    {
        var roles = await RolesForAsync([account.Id], cancellationToken);
        return Map(account, profile, roles.GetValueOrDefault(account.Id) ?? []);
    }

    private async Task<Dictionary<long, IReadOnlyList<string>>> RolesForAsync(IReadOnlyList<long> userIds, CancellationToken cancellationToken)
    {
        var rows = await _db.UserRoles.AsNoTracking()
            .Where(ur => userIds.Contains(ur.UserId))
            .Join(_db.Roles.AsNoTracking(), static ur => ur.RoleId, static r => r.Id, static (ur, r) => new { ur.UserId, r.Name })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(static r => r.UserId).ToDictionary(static g => g.Key, static g => (IReadOnlyList<string>)[.. g.Select(static r => r.Name!).Order(StringComparer.Ordinal)]);
    }

    private async Task<List<string>> ApplyRolesAsync(UserRecord account, IReadOnlyList<string> current, IReadOnlyList<string> wanted, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var remove = current.Except(wanted, StringComparer.Ordinal).ToList();
        var add = wanted.Except(current, StringComparer.Ordinal).ToList();
        if (remove.Count > 0)
        {
            var result = await _users.RemoveFromRolesAsync(account, remove);
            errors.AddRange(result.Errors.Select(static e => e.Description));
        }

        if (add.Count > 0)
        {
            var result = await _users.AddToRolesAsync(account, add);
            errors.AddRange(result.Errors.Select(static e => e.Description));
        }

        if (errors.Count == 0 && (remove.Count > 0 || add.Count > 0))
        {
            var beforeList = string.Join(",", current);
            var afterList = string.Join(",", wanted);
            IdentityLog.RolesChanged(_logger, account.Id, beforeList, afterList);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return errors;
    }

    /// <summary>slug 全站唯一：被占用就加 <c>-2</c>、<c>-3</c>……</summary>
    private Task<string> EnsureUniqueSlugAsync(string slug, long? excludeId, CancellationToken cancellationToken)
    {
        var slugs = _db.UserProfiles.Where(p => excludeId == null || p.UserId != excludeId).Select(static p => p.Slug);
        return UniqueSlug.FindAsync(slugs, slug, cancellationToken);
    }
}
