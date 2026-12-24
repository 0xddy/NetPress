using System.Globalization;
using System.Security.Claims;
using NetPress.Contents;
using NetPress.Hooks;

namespace NetPress.Users;

/// <summary>NetPress 用的声明类型与系统身份。</summary>
public static class NetPressClaims
{
    /// <summary>用户 ID 的声明类型（与 Identity 一致）。</summary>
    public const string UserId = ClaimTypes.NameIdentifier;

    /// <summary>登录名的声明类型（与 Identity 一致）。</summary>
    public const string UserName = ClaimTypes.Name;

    /// <summary>系统身份的声明类型：命令行、任务队列这些没有登录用户的场景，拥有全部能力。</summary>
    public const string SystemIdentity = "np:system";

    /// <summary>认证类型。</summary>
    public const string AuthenticationType = "NetPress";

    /// <summary>个人访问令牌的 ID。</summary>
    public const string TokenId = "np:token-id";

    /// <summary>OAuth 委托身份的客户端标识。</summary>
    public const string OAuthClientId = "np:oauth-client-id";

    /// <summary>
    /// 访问令牌限定的业务能力范围（空格分隔）。
    /// 对个人访问令牌（带 <see cref="TokenId"/>），缺少该声明表示不限并继承用户当前角色全部能力；
    /// 对 OAuth 委托身份（带 <see cref="OAuthClientId"/>），缺少或为空表示闭式零业务能力，须始终经 <see cref="ICapabilityChecker"/> 判定。
    /// </summary>
    public const string TokenScopes = "np:token-scopes";

    /// <summary>系统身份：拥有全部已注册的能力。</summary>
    public static ClaimsPrincipal SystemPrincipal { get; } = new(new ClaimsIdentity([new Claim(SystemIdentity, "true"), new Claim(UserName, "system")], AuthenticationType));

    /// <summary>匿名身份。</summary>
    public static ClaimsPrincipal Anonymous { get; } = new(new ClaimsIdentity());

    /// <summary>由用户 ID 与登录名构造一个已认证的身份（测试、任务队列代用户执行时用）。</summary>
    /// <param name="userId">用户 ID。</param>
    /// <param name="userName">登录名。</param>
    /// <returns>身份。</returns>
    public static ClaimsPrincipal ForUser(long userId, string userName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        return new ClaimsPrincipal(new ClaimsIdentity([new Claim(UserId, userId.ToString(CultureInfo.InvariantCulture)), new Claim(UserName, userName)], AuthenticationType));
    }

    /// <summary>取身份里的用户 ID。</summary>
    /// <param name="principal">身份。</param>
    /// <returns>ID；匿名或系统身份为 <see langword="null"/>。</returns>
    public static long? GetUserId(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return long.TryParse(principal.FindFirst(UserId)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    /// <summary>是否系统身份。</summary>
    /// <param name="principal">身份。</param>
    /// <returns>是则为 <see langword="true"/>。</returns>
    public static bool IsSystem(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.HasClaim(static c => c.Type == SystemIdentity);
    }
}

/// <summary>当前请求的用户。请求作用域；没有 HTTP 上下文（命令行、任务）时是系统身份。</summary>
public interface ICurrentUser
{
    /// <summary>身份。</summary>
    ClaimsPrincipal Principal { get; }

    /// <summary>是否已登录（系统身份也算）。</summary>
    bool IsAuthenticated { get; }

    /// <summary>用户 ID；匿名或系统身份为 <see langword="null"/>。</summary>
    long? Id { get; }

    /// <summary>用户资料；匿名或系统身份为 <see langword="null"/>。请求内缓存。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>用户。</returns>
    ValueTask<User?> GetUserAsync(CancellationToken cancellationToken = default);
}

/// <summary>能力判定（相当于 WordPress 的 <c>user_can</c>）：角色能力 ∩ 注册表，管理员与系统身份拥有全部。请求内缓存。</summary>
public interface ICapabilityChecker
{
    /// <summary>某个身份拥有的全部能力（已过 <c>Auth.UserCapabilities</c>）。</summary>
    /// <param name="principal">身份。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>能力集合。</returns>
    ValueTask<IReadOnlySet<string>> CapabilitiesAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default);

    /// <summary>是否拥有某个能力。</summary>
    /// <param name="principal">身份。</param>
    /// <param name="capability">能力名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>有则为 <see langword="true"/>。</returns>
    ValueTask<bool> HasAsync(ClaimsPrincipal principal, string capability, CancellationToken cancellationToken = default);

    /// <summary>是否拥有全部这些能力。</summary>
    /// <param name="principal">身份。</param>
    /// <param name="capabilities">能力名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>都有为 <see langword="true"/>。</returns>
    ValueTask<bool> HasAllAsync(ClaimsPrincipal principal, IReadOnlyList<string> capabilities, CancellationToken cancellationToken = default);
}

/// <summary>对一条内容的操作（19「对象级检查」）。</summary>
public enum ContentOperation
{
    /// <summary>读（后台看、API 取）。已发布的人人可读。</summary>
    Read,

    /// <summary>新建该类型的内容。</summary>
    Create,

    /// <summary>编辑。</summary>
    Edit,

    /// <summary>发布（或改成其它公开状态）。</summary>
    Publish,

    /// <summary>删除（含进回收站）。</summary>
    Delete,
}

/// <summary>把「对这篇做这个操作」翻译成需要的能力时的参数。</summary>
/// <param name="Operation">操作。</param>
/// <param name="ContentType">内容类型。</param>
/// <param name="Content">内容；新建时为 <see langword="null"/>。</param>
/// <param name="User">身份。</param>
public sealed record RequiredCapabilitiesArgs(ContentOperation Operation, string ContentType, Content? Content, ClaimsPrincipal User);

/// <summary>内容的资源授权：作者、状态、类型决定需要哪些能力（相当于 WordPress 的 <c>map_meta_cap</c>）。请求作用域。</summary>
public interface IContentAuthorizer
{
    /// <summary>能否对这条内容做这个操作。</summary>
    /// <param name="principal">身份。</param>
    /// <param name="operation">操作。</param>
    /// <param name="content">内容。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可以为 <see langword="true"/>。</returns>
    ValueTask<bool> CanAsync(ClaimsPrincipal principal, ContentOperation operation, Content content, CancellationToken cancellationToken = default);

    /// <summary>能否新建某类型的内容。</summary>
    /// <param name="principal">身份。</param>
    /// <param name="contentType">内容类型。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可以为 <see langword="true"/>。</returns>
    ValueTask<bool> CanCreateAsync(ClaimsPrincipal principal, string contentType, CancellationToken cancellationToken = default);

    /// <summary>这个操作需要的能力（已过 <c>Auth.RequiredCapabilities</c>）。</summary>
    /// <param name="principal">身份。</param>
    /// <param name="operation">操作。</param>
    /// <param name="contentType">内容类型。</param>
    /// <param name="content">内容；新建时为 <see langword="null"/>。</param>
    /// <returns>能力名；空表示人人可做。</returns>
    IReadOnlyList<string> RequiredCapabilities(ClaimsPrincipal principal, ContentOperation operation, string contentType, Content? content);
}

/// <summary>授权钩子。</summary>
public static class AuthHooks
{
    /// <summary>改「操作 → 需要的能力」映射（相当于 WordPress 的 <c>map_meta_cap</c>）。</summary>
    public static readonly FilterHook<IReadOnlyList<string>, RequiredCapabilitiesArgs> RequiredCapabilities = new("auth.required-capabilities");

    /// <summary>改某个身份拥有的能力（相当于 WordPress 的 <c>user_has_cap</c>）。</summary>
    public static readonly FilterHook<ISet<string>, ClaimsPrincipal> UserCapabilities = new("auth.user-capabilities");
}
