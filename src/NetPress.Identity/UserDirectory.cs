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
public sealed class UserDirectory : IUserDirectory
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

    internal RequestAuthContext? AuthContext { get; set; }

    /// <summary>创建目录。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="users">Identity 的用户管理器。</param>
    /// <param name="roles">角色目录。</param>
    /// <param name="slugs">slug 生成器。</param>
    /// <param name="hooks">钩子。</param>
    /// <param name="timeProvider">时钟。</param>
    /// <param name="logger">日志。</param>
    public UserDirectory(NetPressDbContext db, UserManager<UserRecord> users, IRoleDirectory roles, ISlugGenerator slugs, IHooks hooks, TimeProvider timeProvider, ILogger<UserDirectory> logger)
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
    public async Task<UserPage> QueryAsync(UserQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, UserQuery.MaxPageSize);
        var source = _db.Users.AsNoTracking()
            .Join(_db.UserProfiles.AsNoTracking(), static u => u.Id, static p => p.UserId, static (u, p) => new { Account = u, Profile = p });
        if (query.Ids.Count > 0)
        {
            var ids = query.Ids;
            source = source.Where(x => ids.Contains(x.Account.Id));
        }
        if (query.ExcludeIds.Count > 0)
        {
            var excluded = query.ExcludeIds;
            source = source.Where(x => !excluded.Contains(x.Account.Id));
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + DatabaseDialect.EscapeLike(query.Search.Trim().ToLowerInvariant()) + "%";
            source = source.Where(x => EF.Functions.Like(ContentSearchFunctions.Fold(x.Account.UserName)!, pattern, DatabaseDialect.LikeEscape)
                || EF.Functions.Like(ContentSearchFunctions.Fold(x.Profile.DisplayName)!, pattern, DatabaseDialect.LikeEscape)
                || EF.Functions.Like(ContentSearchFunctions.Fold(x.Account.Email)!, pattern, DatabaseDialect.LikeEscape));
        }

        if (!string.IsNullOrWhiteSpace(query.DisplayNameSearch))
        {
            var pattern = "%" + DatabaseDialect.EscapeLike(query.DisplayNameSearch.Trim().ToLowerInvariant()) + "%";
            source = source.Where(x => EF.Functions.Like(ContentSearchFunctions.Fold(x.Profile.DisplayName)!, pattern, DatabaseDialect.LikeEscape));
        }

        if (!string.IsNullOrWhiteSpace(query.PublicNameSearch))
        {
            var pattern = "%" + DatabaseDialect.EscapeLike(query.PublicNameSearch.Trim().ToLowerInvariant()) + "%";
            source = source.Where(x => EF.Functions.Like(ContentSearchFunctions.Fold(x.Profile.DisplayName)!, pattern, DatabaseDialect.LikeEscape)
                || EF.Functions.Like(ContentSearchFunctions.Fold(x.Profile.Slug)!, pattern, DatabaseDialect.LikeEscape));
        }

        if (query.Roles.Count > 0)
        {
            var names = query.Roles;
            var roleIds = _db.Roles.Where(r => names.Contains(r.Name!)).Select(static r => r.Id);
            source = source.Where(x => _db.UserRoles.Any(ur => ur.UserId == x.Account.Id && roleIds.Contains(ur.RoleId)));
        }

        if (query.Role is { } role)
        {
            var roleIds = _db.Roles.Where(r => r.Name == role).Select(static r => r.Id);
            source = source.Where(x => _db.UserRoles.Any(ur => ur.UserId == x.Account.Id && roleIds.Contains(ur.RoleId)));
        }

        var ordered = query.Order switch
        {
            UserOrder.UserName => source.OrderBy(static x => x.Account.UserName).ThenBy(static x => x.Account.Id),
            UserOrder.CreatedDescending => source.OrderByDescending(static x => x.Profile.CreatedAt).ThenByDescending(static x => x.Account.Id),
            _ => source.OrderBy(static x => x.Profile.DisplayName).ThenBy(static x => x.Account.Id),
        };

        if (page == 1)
        {
            // 第 1 页未满页时总数即行数，免去一次多余的 COUNT(*) 往返。
            var firstRows = await ordered.Take(size).ToListAsync(cancellationToken);
            if (firstRows.Count == 0)
            {
                return new UserPage([], page, size, 0);
            }

            var firstTotal = firstRows.Count < size ? firstRows.Count : await source.CountAsync(cancellationToken);
            var firstRoles = await RolesForAsync([.. firstRows.Select(static r => r.Account.Id)], cancellationToken);
            return new UserPage([.. firstRows.Select(r => Map(r.Account, r.Profile, firstRoles.GetValueOrDefault(r.Account.Id) ?? []))], page, size, firstTotal);
        }

        var total = await source.CountAsync(cancellationToken);
        if ((long)(page - 1) * size >= total)
        {
            return new UserPage([], page, size, total);
        }

        var rows = await ordered.Skip((page - 1) * size).Take(size).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return new UserPage([], page, size, total);
        }

        var roles = await RolesForAsync([.. rows.Select(static r => r.Account.Id)], cancellationToken);
        return new UserPage([.. rows.Select(r => Map(r.Account, r.Profile, roles.GetValueOrDefault(r.Account.Id) ?? []))], page, size, total);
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
        var account = await _users.FindByNameAsync(userNameOrEmail.Trim()) ?? (userNameOrEmail.Contains('@', StringComparison.Ordinal) ? await _users.FindByEmailAsync(userNameOrEmail.Trim()) : null);
        if (account is null || await _users.IsLockedOutAsync(account))
        {
            _ = _users.PasswordHasher.VerifyHashedPassword(account ?? new UserRecord(), DummyPasswordHash, password);
            return null;
        }

        var verified = string.IsNullOrEmpty(account.PasswordHash)
            ? (_users.PasswordHasher.VerifyHashedPassword(account, DummyPasswordHash, password) == PasswordVerificationResult.Success ? PasswordVerificationResult.Failed : PasswordVerificationResult.Failed)
            : _users.PasswordHasher.VerifyHashedPassword(account, account.PasswordHash, password);
        if (verified == PasswordVerificationResult.Failed)
        {
            await _users.AccessFailedAsync(account);
            return null;
        }

        if (verified == PasswordVerificationResult.SuccessRehashNeeded)
        {
            account.PasswordHash = _users.PasswordHasher.HashPassword(account, password);
            await _users.UpdateAsync(account);
        }

        await _users.ResetAccessFailedCountAsync(account);
        return await GetAsync(account.Id, cancellationToken);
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
        await using (var tx = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null)
        {
            await _db.Contents.Where(c => c.AuthorId == id).ExecuteUpdateAsync(s => s.SetProperty(static c => c.AuthorId, reassignTo), cancellationToken);
            await _db.ContentRevisions.Where(r => r.AuthorId == id).ExecuteUpdateAsync(s => s.SetProperty(static r => r.AuthorId, reassignTo), cancellationToken);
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
    public async Task<bool> UnlockAsync(long id, CancellationToken cancellationToken = default)
    {
        if (!await _db.Users.AsNoTracking().AnyAsync(u => u.Id == id, cancellationToken))
        {
            return false;
        }

        var account = await _users.FindByIdAsync(id.ToString(CultureInfo.InvariantCulture));
        if (account is null)
        {
            return false;
        }

        // 锁定有两处来源：连续输错密码（LockoutEnd + AccessFailedCount）与管理员禁用（只有 LockoutEnd），两处一起清
        var cleared = await _users.SetLockoutEndDateAsync(account, null);
        if (!cleared.Succeeded)
        {
            throw new UserException($"解锁用户 {id} 失败：{string.Join("；", cleared.Errors.Select(static e => e.Description))}");
        }

        var reset = await _users.ResetAccessFailedCountAsync(account);
        if (!reset.Succeeded)
        {
            throw new UserException($"解锁用户 {id} 失败：{string.Join("；", reset.Errors.Select(static e => e.Description))}");
        }

        AuthContext?.Invalidate(id);
        return true;
    }

    private User Map(UserRecord account, UserProfileRecord profile, IReadOnlyList<string> roles) => new()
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
        IsLockedOut = account.LockoutEnd is { } end && end > _time.GetUtcNow(),
        CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(profile.CreatedAt, DateTimeKind.Utc)),
        UpdatedAt = new DateTimeOffset(DateTime.SpecifyKind(profile.UpdatedAt, DateTimeKind.Utc)),
        Version = profile.Version,
    };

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
