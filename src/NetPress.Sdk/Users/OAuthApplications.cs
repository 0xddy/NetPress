namespace NetPress.Users;

/// <summary>已登记的 OAuth 公共客户端，使用授权码与 PKCE。</summary>
/// <param name="ClientId">客户端标识。</param>
/// <param name="Name">显示名称。</param>
/// <param name="RedirectUris">允许的完整回调地址。</param>
/// <param name="Scopes">允许申请的能力范围。</param>
public sealed record OAuthApplication(string ClientId, string Name, IReadOnlyList<string> RedirectUris, IReadOnlyList<string> Scopes);

/// <summary>登记 OAuth 公共客户端所需的信息。</summary>
public sealed record OAuthApplicationDraft
{
    /// <summary>显示名称。</summary>
    public required string Name { get; init; }

    /// <summary>HTTPS 回调地址，环回地址可以使用 HTTP。</summary>
    public required IReadOnlyList<string> RedirectUris { get; init; }

    /// <summary>允许申请的能力名，用户同意时仍须拥有这些能力。</summary>
    public IReadOnlyList<string> Scopes { get; init; } = [];
}

/// <summary>用户授予第三方应用的访问权限。</summary>
/// <param name="Id">授权标识。</param>
/// <param name="ClientId">客户端标识。</param>
/// <param name="ApplicationName">应用名称。</param>
/// <param name="CreatedAt">授权时间。</param>
/// <param name="Scopes">已授予的能力范围。</param>
public sealed record OAuthGrant(string Id, string ClientId, string ApplicationName, DateTimeOffset? CreatedAt, IReadOnlyList<string> Scopes);

/// <summary>OAuth 应用登记与当前用户的授权管理。应用管理要求站点设置能力，委托令牌不可操作。</summary>
public interface IOAuthApplicationService
{
    /// <summary>列出已登记的应用。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>应用列表。</returns>
    Task<IReadOnlyList<OAuthApplication>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>登记公共客户端，生成唯一客户端标识。</summary>
    /// <param name="draft">应用信息。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已登记的应用。</returns>
    Task<OAuthApplication> CreateAsync(OAuthApplicationDraft draft, CancellationToken cancellationToken = default);

    /// <summary>删除应用及其令牌与授权。</summary>
    /// <param name="clientId">客户端标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在并删除时为真。</returns>
    Task<bool> DeleteAsync(string clientId, CancellationToken cancellationToken = default);

    /// <summary>列出当前用户仍有效的授权。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>授权列表。</returns>
    Task<IReadOnlyList<OAuthGrant>> ListGrantsAsync(CancellationToken cancellationToken = default);

    /// <summary>撤销当前用户的一项授权，其关联令牌随即失效。</summary>
    /// <param name="id">授权标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在且属于当前用户时为真。</returns>
    Task<bool> RevokeGrantAsync(string id, CancellationToken cancellationToken = default);
}
