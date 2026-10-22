namespace NetPress.Users;

/// <summary>个人访问令牌（相当于 WordPress 的应用密码）：前缀可识别、只存哈希、可限能力范围与过期时间、可单独吊销（19「认证」）。</summary>
public sealed record AccessToken
{
    /// <summary>内部主键。</summary>
    public required long Id { get; init; }

    /// <summary>所属用户。</summary>
    public required long UserId { get; init; }

    /// <summary>名字（「CI」「博客客户端」……）。</summary>
    public required string Name { get; init; }

    /// <summary>可识别前缀（令牌的前段，明文保存，用来定位）。</summary>
    public required string Prefix { get; init; }

    /// <summary>能力范围；<see langword="null"/> 表示用户的全部能力。</summary>
    public IReadOnlyList<string>? Scopes { get; init; }

    /// <summary>过期时间；<see langword="null"/> 不过期。</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>最后使用时间。</summary>
    public DateTimeOffset? LastUsedAt { get; init; }

    /// <summary>创建时间。</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>吊销时间；<see langword="null"/> 有效。</summary>
    public DateTimeOffset? RevokedAt { get; init; }

    /// <summary>此刻是否可用。</summary>
    /// <param name="now">此刻。</param>
    /// <returns>没吊销也没过期为 <see langword="true"/>。</returns>
    public bool IsActive(DateTimeOffset now) => RevokedAt is null && (ExpiresAt is null || ExpiresAt > now);
}

/// <summary>刚创建的令牌：明文只在这一次返回。</summary>
/// <param name="Token">令牌。</param>
/// <param name="Secret">明文，形如 <c>np_xxxxxxxx_…</c>。</param>
public sealed record AccessTokenCreated(AccessToken Token, string Secret);

/// <summary>令牌验证通过。</summary>
/// <param name="User">用户。</param>
/// <param name="Token">令牌。</param>
public sealed record AccessTokenAuthenticated(User User, AccessToken Token);

/// <summary>个人访问令牌的管理与验证。请求作用域服务。</summary>
public interface IAccessTokenService
{
    /// <summary>创建令牌。明文只返回这一次。</summary>
    /// <param name="userId">用户。</param>
    /// <param name="name">名字。</param>
    /// <param name="scopes">能力范围；<see langword="null"/> 不限。</param>
    /// <param name="expiresAt">过期时间；<see langword="null"/> 不过期。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>令牌与明文。</returns>
    /// <exception cref="UserNotFoundException">用户不存在。</exception>
    Task<AccessTokenCreated> CreateAsync(long userId, string name, IReadOnlyList<string>? scopes = null, DateTimeOffset? expiresAt = null, CancellationToken cancellationToken = default);

    /// <summary>某个用户的全部令牌（含已吊销的）。</summary>
    /// <param name="userId">用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>令牌，新的在前。</returns>
    Task<IReadOnlyList<AccessToken>> ListAsync(long userId, CancellationToken cancellationToken = default);

    /// <summary>吊销。</summary>
    /// <param name="id">令牌 ID。</param>
    /// <param name="userId">限定所属用户；<see langword="null"/> 不限。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在且这次吊销了。</returns>
    Task<bool> RevokeAsync(long id, long? userId = null, CancellationToken cancellationToken = default);

    /// <summary>验证明文令牌。</summary>
    /// <param name="secret">明文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>用户与令牌；无效、吊销、过期或用户被锁为 <see langword="null"/>。</returns>
    Task<AccessTokenAuthenticated?> AuthenticateAsync(string secret, CancellationToken cancellationToken = default);
}
