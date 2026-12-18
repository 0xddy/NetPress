using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Data.Entities;

namespace NetPress.Identity;

/// <summary>
/// 遵循注入 <see cref="TimeProvider"/> 的用户管理器：修复默认 <see cref="UserManager{TUser}"/> 在
/// <see cref="IsLockedOutAsync"/> 与 <see cref="AccessFailedAsync"/> 中写死系统墙钟导致测试假时钟失真及边界不一致的问题，
/// 并确保 <c>LockoutEnabled == false</c> 时不会因连续密码错误触发自动锁定、但已有未来 <c>LockoutEnd</c> 仍生效。
/// </summary>
internal sealed class NetPressUserManager : UserManager<UserRecord>
{
    private readonly TimeProvider _time;

    public NetPressUserManager(
        IUserStore<UserRecord> store,
        IOptions<IdentityOptions> optionsAccessor,
        IPasswordHasher<UserRecord> passwordHasher,
        IEnumerable<IUserValidator<UserRecord>> userValidators,
        IEnumerable<IPasswordValidator<UserRecord>> passwordValidators,
        ILookupNormalizer keyNormalizer,
        IdentityErrorDescriber errors,
        IServiceProvider services,
        ILogger<UserManager<UserRecord>> logger,
        TimeProvider timeProvider)
        : base(store, optionsAccessor, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _time = timeProvider;
    }

    /// <inheritdoc />
    public override async Task<bool> IsLockedOutAsync(UserRecord user)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        if (Store is not IUserLockoutStore<UserRecord> lockoutStore)
        {
            return false;
        }

        var lockoutEnd = await lockoutStore.GetLockoutEndDateAsync(user, CancellationToken);
        return UserLockout.IsActive(lockoutEnd, _time.GetUtcNow());
    }

    /// <inheritdoc />
    public override async Task<IdentityResult> AccessFailedAsync(UserRecord user)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        if (Store is not IUserLockoutStore<UserRecord> lockoutStore)
        {
            return IdentityResult.Success;
        }

        if (!await lockoutStore.GetLockoutEnabledAsync(user, CancellationToken))
        {
            return IdentityResult.Success;
        }

        var count = await lockoutStore.IncrementAccessFailedCountAsync(user, CancellationToken);
        if (count >= Options.Lockout.MaxFailedAccessAttempts)
        {
            var now = _time.GetUtcNow();
            var until = UserLockout.NormalizeUntil(now.Add(Options.Lockout.DefaultLockoutTimeSpan), now);
            await lockoutStore.SetLockoutEndDateAsync(user, until, CancellationToken);
            await lockoutStore.ResetAccessFailedCountAsync(user, CancellationToken);
        }

        return await Store.UpdateAsync(user, CancellationToken);
    }

    /// <summary>绕过用户名/邮箱校验与旧锁定启用检查，直接通过底层存储单次原子持久化账户变更。</summary>
    internal Task<IdentityResult> UpdateLockoutStoreAsync(UserRecord user, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        cancellationToken.ThrowIfCancellationRequested();
        return Store.UpdateAsync(user, cancellationToken);
    }
}
