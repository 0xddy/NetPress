namespace NetPress.Users;

/// <summary>已登记的 OAuth 公共客户端，使用授权码、S256 PKCE，并可按需启用离线刷新令牌。</summary>
/// <param name="ClientId">客户端标识。</param>
/// <param name="Name">显示名称。</param>
/// <param name="RedirectUris">允许的回调地址（HTTPS、回环 HTTP 或 RFC 8252 单斜杠反向域名私有 Scheme）。</param>
/// <param name="Scopes">允许申请的业务能力范围及可选协议范围（如 <c>offline_access</c>）。</param>
public sealed record OAuthApplication(string ClientId, string Name, IReadOnlyList<string> RedirectUris, IReadOnlyList<string> Scopes);

/// <summary>登记 OAuth 公共客户端所需的信息。</summary>
public sealed record OAuthApplicationDraft
{
    /// <summary>显示名称。</summary>
    public required string Name { get; init; }

    /// <summary>
    /// 回调地址列表：允许 <c>https://</c>、回环 <c>http://127.0.0.1[:port]/...</c> / <c>http://[::1][:port]/...</c>
    /// 以及 RFC 8252 单斜杠反向域名私有 Scheme（如 <c>com.example.app:/callback</c>）；禁止通配符、片段与用户信息。
    /// 全部为非回环 HTTPS 时默认启用可复用同意的 Web 应用策略，含回环或私有 Scheme 时按原生应用处理。
    /// </summary>
    public required IReadOnlyList<string> RedirectUris { get; init; }

    /// <summary>
    /// 允许申请的业务能力名及可选协议范围（当前仅支持 <c>offline_access</c> 启用刷新令牌）。
    /// 业务能力受用户当前角色动态约束；未申请业务能力（含仅申请 <c>offline_access</c>）的委托令牌有效业务能力严格为空。
    /// </summary>
    public IReadOnlyList<string> Scopes { get; init; } = [];
}

/// <summary>用户授予第三方应用的访问权限。</summary>
/// <param name="Id">授权标识。</param>
/// <param name="ClientId">客户端标识。</param>
/// <param name="ApplicationName">应用名称。</param>
/// <param name="CreatedAt">授权时间。</param>
/// <param name="Scopes">已授予的业务能力与协议范围（如 <c>offline_access</c>）。</param>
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

    /// <summary>删除应用及其全部关联令牌与授权，关联访问令牌与刷新令牌随即失效。</summary>
    /// <param name="clientId">客户端标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在并删除时为真。</returns>
    Task<bool> DeleteAsync(string clientId, CancellationToken cancellationToken = default);

    /// <summary>列出当前用户仍有效的授权。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>授权列表。</returns>
    Task<IReadOnlyList<OAuthGrant>> ListGrantsAsync(CancellationToken cancellationToken = default);

    /// <summary>撤销当前用户的一项授权并级联撤销其全部关联令牌，访问令牌与刷新令牌随即失效。</summary>
    /// <param name="id">授权标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在且属于当前用户并完成撤销时为真。</returns>
    Task<bool> RevokeGrantAsync(string id, CancellationToken cancellationToken = default);
}
