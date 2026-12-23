using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using NetPress.Contents;
using NetPress.Hooks;

namespace NetPress.Users;

/// <summary>对某个用户的轻量引用。</summary>
/// <param name="Id">用户 ID。</param>
public readonly record struct UserRef(long Id);

/// <summary>一个用户：Identity 的账户加 <c>user_profiles</c> 的资料（19「用户数据」）。不可变；修改走 <see cref="ToDraft"/> → <see cref="IUserDirectory.SaveAsync"/>。</summary>
public sealed record User
{
    /// <summary>内部主键。</summary>
    public required long Id { get; init; }

    /// <summary>登录名。</summary>
    public required string UserName { get; init; }

    /// <summary>邮箱。</summary>
    public required string Email { get; init; }

    /// <summary>显示名。</summary>
    public required string DisplayName { get; init; }

    /// <summary>slug，作者归档 <c>/author/{slug}</c> 用；全站唯一。</summary>
    public required string Slug { get; init; }

    /// <summary>简介。</summary>
    public string? Bio { get; init; }

    /// <summary>站点（个人网址，同 WordPress 的 <c>user_url</c>）；用户发评论时记成评论的作者网址。</summary>
    public string? Website { get; init; }

    /// <summary>头像媒体 ID（媒体模块加入后生效）。</summary>
    public long? AvatarMediaId { get; init; }

    /// <summary>插件给用户挂的字段。</summary>
    public IReadOnlyDictionary<string, JsonElement> Fields { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>角色名。</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>是否被锁定（Identity 锁定或管理员禁用）。</summary>
    public bool IsLockedOut { get; init; }

    /// <summary>当前生效的锁定截止时间（UTC）；未锁定或已过期为 <see langword="null"/>。</summary>
    public DateTimeOffset? LockoutEnd { get; init; }

    /// <summary>创建时间。</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>资料最后更新时间。</summary>
    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>最后一次成功登录时间；从未登录为 <see langword="null"/>。</summary>
    public DateTimeOffset? LastLoginAt { get; init; }

    /// <summary>最后一次成功登录的客户端 IP（仅含纯净 IP，不含端口）；从未登录或无记录为 <see langword="null"/>。</summary>
    public string? LastLoginIp { get; init; }

    /// <summary>资料的乐观并发版本号。</summary>
    public required int Version { get; init; }

    /// <summary>引用。</summary>
    public UserRef Ref => new(Id);

    /// <summary>是否有某个角色。</summary>
    /// <param name="role">角色名。</param>
    /// <returns>有则为 <see langword="true"/>。</returns>
    public bool IsInRole(string role) => Roles.Contains(role, StringComparer.Ordinal);

    /// <summary>按值比较。</summary>
    /// <param name="other">另一个用户。</param>
    /// <returns>相等时为 <see langword="true"/>。</returns>
    public bool Equals(User? other) =>
        other is not null
        && Id == other.Id && UserName == other.UserName && Email == other.Email && DisplayName == other.DisplayName && Slug == other.Slug
        && Bio == other.Bio && Website == other.Website && AvatarMediaId == other.AvatarMediaId && ContentFields.Equal(Fields, other.Fields) && Roles.SequenceEqual(other.Roles)
        && IsLockedOut == other.IsLockedOut && LockoutEnd == other.LockoutEnd && CreatedAt == other.CreatedAt && UpdatedAt == other.UpdatedAt
        && LastLoginAt == other.LastLoginAt && string.Equals(LastLoginIp, other.LastLoginIp, StringComparison.Ordinal)
        && Version == other.Version;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, UserName, Email, Slug, Version);

    /// <summary>转成草稿以便修改后保存。</summary>
    /// <returns>草稿。</returns>
    public UserDraft ToDraft() => new()
    {
        Id = Id,
        Version = Version,
        UserName = UserName,
        Email = Email,
        DisplayName = DisplayName,
        Slug = Slug,
        Bio = Bio,
        Website = Website,
        AvatarMediaId = AvatarMediaId,
        Fields = Fields,
        Roles = Roles,
    };
}

/// <summary>要保存的用户。新用户 <see cref="Id"/> 为 <see langword="null"/>，必须给密码。</summary>
public sealed record UserDraft
{
    /// <summary>已有用户的 ID；新用户为 <see langword="null"/>。</summary>
    public long? Id { get; init; }

    /// <summary>读到的资料版本号。</summary>
    public int Version { get; init; }

    /// <summary>登录名。</summary>
    public string UserName { get; init; } = "";

    /// <summary>邮箱。</summary>
    public string Email { get; init; } = "";

    /// <summary>显示名；为空取登录名。</summary>
    public string? DisplayName { get; init; }

    /// <summary>slug；为空由显示名生成并保证唯一。</summary>
    public string? Slug { get; init; }

    /// <summary>简介。</summary>
    public string? Bio { get; init; }

    /// <summary>站点（个人网址）；空为没有。没写协议的补 <c>http://</c>，只认 http(s)。</summary>
    public string? Website { get; init; }

    /// <summary>头像媒体 ID。</summary>
    public long? AvatarMediaId { get; init; }

    /// <summary>字段值。</summary>
    public IReadOnlyDictionary<string, JsonElement> Fields { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>角色；<see langword="null"/> 表示不改（新用户为 <see langword="null"/> 时是订阅者）。</summary>
    public IReadOnlyList<string>? Roles { get; init; }

    /// <summary>是否新用户。</summary>
    public bool IsNew => Id is null;
}

/// <summary>用户排序。</summary>
public enum UserOrder
{
    /// <summary>显示名正序。</summary>
    DisplayName = 0,

    /// <summary>登录名正序。</summary>
    UserName = 1,

    /// <summary>创建时间倒序。</summary>
    CreatedDescending = 2,

    /// <summary>用户 ID 正序。</summary>
    IdAscending = 3,

    /// <summary>用户 ID 倒序。</summary>
    IdDescending = 4,

    /// <summary>登录名倒序。</summary>
    UserNameDescending = 5,

    /// <summary>创建时间正序。</summary>
    CreatedAscending = 6,

    /// <summary>最后登录时间倒序（从未登录的排在末尾）。</summary>
    LastLoginDescending = 7,

    /// <summary>最后登录时间正序（从未登录的排在末尾）。</summary>
    LastLoginAscending = 8,
}

/// <summary>可信插件代码提供的用户筛选子查询：SELECT 返回 <c>user_id</c> 列（SQL 标识符来自插件，值使用参数，不带尾部分号）。</summary>
/// <param name="UserIdQuery">返回 <c>user_id</c> 列的可组合查询。</param>
/// <param name="Exclude">为 <see langword="true"/> 时排除匹配的用户；否则仅保留匹配的用户。</param>
public sealed record UserRelationalFilter(FormattableString UserIdQuery, bool Exclude = false);

/// <summary>按插件已有关系数据中的整数排序。Projection 必须保证每个非空 <c>user_id</c> 最多返回一行，输出 <c>user_id</c> 与可空整数 <c>sort_value</c>；缺失值与 NULL 排在末尾，同值按用户 ID 正序。</summary>
/// <param name="Projection">返回唯一 <c>user_id</c> 与整数 <c>sort_value</c> 的可组合 SELECT（SQL 标识符来自插件，值使用参数，不带尾部分号）。</param>
/// <param name="Descending">数值是否倒序。</param>
public sealed record UserNumericOrder(FormattableString Projection, bool Descending);

/// <summary>用户查询。不可变。</summary>
public sealed record UserQuery
{
    /// <summary>默认每页条数。</summary>
    public const int DefaultPageSize = 20;

    /// <summary>每页上限。</summary>
    public const int MaxPageSize = 200;

    /// <summary>登录名、显示名或邮箱包含。</summary>
    public string? Search { get; init; }

    /// <summary>仅按显示名搜索，不匹配登录名或邮箱；用于作者等公开资料选择。</summary>
    public string? DisplayNameSearch { get; init; }

    /// <summary>按公开展示名或作者短名搜索；不匹配邮箱，筛选先于分页与计数。</summary>
    public string? PublicNameSearch { get; init; }

    /// <summary>只要有这个角色的。</summary>
    public string? Role { get; init; }

    /// <summary>属于任一指定角色的账户；空时不限，可与 <see cref="Role"/> 组合限制。</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>只要这些 ID。</summary>
    public IReadOnlyList<long> Ids { get; init; } = [];

    /// <summary>排除这些账户，筛选先于总数统计与分页。</summary>
    public IReadOnlyList<long> ExcludeIds { get; init; } = [];

    /// <summary>页码，从 1 起。</summary>
    public int Page { get; init; } = 1;

    /// <summary>每页条数。</summary>
    public int PageSize { get; init; } = DefaultPageSize;

    /// <summary>排序。</summary>
    public UserOrder Order { get; init; } = UserOrder.DisplayName;

    /// <summary>插件关系筛选条件（全部以 AND 组合），只能由可信服务端代码指定。</summary>
    [JsonIgnore]
    public IReadOnlyList<UserRelationalFilter> RelationalFilters { get; init; } = [];

    /// <summary>在数据库分页前从插件关系数据取得整数排序值（优先于 <see cref="Order"/>），只能由可信服务端代码指定。</summary>
    [JsonIgnore]
    public UserNumericOrder? OrderByNumber { get; init; }

    /// <summary>分页。</summary>
    /// <param name="page">页码。</param>
    /// <param name="size">每页条数。</param>
    /// <returns>查询。</returns>
    public UserQuery Paged(int page, int size = DefaultPageSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        return this with { Page = page, PageSize = Math.Min(size, MaxPageSize) };
    }
}

/// <summary>一页用户。</summary>
/// <param name="Items">本页用户。</param>
/// <param name="Page">页码。</param>
/// <param name="PageSize">每页条数。</param>
/// <param name="Total">总条数。</param>
public sealed record UserPage(IReadOnlyList<User> Items, int Page, int PageSize, int Total)
{
    /// <summary>总页数。</summary>
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

/// <summary>保存用户的结果。</summary>
public sealed record UserSaveResult
{
    private UserSaveResult()
    {
    }

    /// <summary>是否没存成（校验不通过或被否决）。</summary>
    public bool Vetoed => User is null;

    /// <summary>保存后的用户；没存成为 <see langword="null"/>。</summary>
    public User? User { get; private init; }

    /// <summary>原因；成功时为空。</summary>
    public IReadOnlyList<string> Messages { get; private init; } = [];

    /// <summary>成功。</summary>
    /// <param name="user">保存后的用户。</param>
    /// <returns>结果。</returns>
    public static UserSaveResult Saved(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new UserSaveResult { User = user };
    }

    /// <summary>没存成。</summary>
    /// <param name="messages">原因。</param>
    /// <returns>结果。</returns>
    public static UserSaveResult Rejected(IReadOnlyList<string> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return new UserSaveResult { Messages = messages };
    }
}

/// <summary>保存用户前，可否决。</summary>
/// <param name="Draft">即将保存的草稿（slug 已生成）。</param>
/// <param name="Before">修改前的用户；新建为 <see langword="null"/>。</param>
public sealed record UserSaving(UserDraft Draft, User? Before) : VetoableArgs;

/// <summary>用户保存后。</summary>
/// <param name="User">保存后的用户。</param>
/// <param name="Before">修改前的用户；新建为 <see langword="null"/>。</param>
/// <param name="IsNew">是否新建。</param>
public sealed record UserSaved(User User, User? Before, bool IsNew);

/// <summary>角色变更后。</summary>
/// <param name="User">变更后的用户。</param>
/// <param name="Before">原角色。</param>
public sealed record UserRolesChanged(User User, IReadOnlyList<string> Before);

/// <summary>用户删除后。</summary>
/// <param name="User">被删的用户。</param>
/// <param name="ReassignedTo">内容转给了谁；<see langword="null"/> 为内容一并删除。</param>
public sealed record UserDeleted(User User, long? ReassignedTo);

/// <summary>登录方式。</summary>
public static class SignInMethods
{
    /// <summary>cookie 登录（后台登录页、前台登录表单、REST 的 <c>/account/login</c>）。</summary>
    public const string Cookie = "cookie";

    /// <summary>个人访问令牌。</summary>
    public const string Token = "token";
}

/// <summary>登录成功后。</summary>
/// <param name="UserId">用户 ID。</param>
/// <param name="UserName">登录名。</param>
/// <param name="Method">登录方式，见 <see cref="SignInMethods"/>。</param>
/// <param name="Ip">来源 IP；取不到为 <see langword="null"/>。</param>
public sealed record UserSignedIn(long UserId, string UserName, string Method, string? Ip);

/// <summary>密码改过之后（自己改、管理员重置、找回密码都算）。</summary>
/// <param name="User">用户。</param>
/// <param name="ByReset">是不是走「找回密码」的令牌改的。</param>
public sealed record UserPasswordChanged(User User, bool ByReset);

/// <summary>用户锁定状态变更后（<see cref="IUserDirectory.LockAsync"/> 或 <see cref="IUserDirectory.UnlockAsync"/>）。</summary>
/// <param name="User">变更后的用户快照。</param>
/// <param name="PreviousLockoutEnd">变更前仍有效的锁定截止时间（UTC）；原先未锁定或已过期为 <see langword="null"/>。</param>
/// <param name="LockoutEnd">变更后当前生效的锁定截止时间（UTC，与 <see cref="NetPress.Users.User.LockoutEnd"/> 一致）；已解锁为 <see langword="null"/>。</param>
public sealed record UserLockoutChanged(User User, DateTimeOffset? PreviousLockoutEnd, DateTimeOffset? LockoutEnd);

/// <summary>用户钩子。</summary>
public static class UserHooks
{
    /// <summary>保存前，可否决。</summary>
    public static readonly ActionHook<UserSaving> Saving = new("user.saving");

    /// <summary>保存后。相当于 WordPress 的 <c>user_register</c> / <c>profile_update</c>。</summary>
    public static readonly ActionHook<UserSaved> Saved = new("user.saved");

    /// <summary>角色变更后。相当于 WordPress 的 <c>set_user_role</c>。</summary>
    public static readonly ActionHook<UserRolesChanged> RolesChanged = new("user.roles-changed");

    /// <summary>删除后。相当于 WordPress 的 <c>deleted_user</c>。</summary>
    public static readonly ActionHook<UserDeleted> Deleted = new("user.deleted");

    /// <summary>登录成功后（cookie 登录在签票据处触发）。相当于 WordPress 的 <c>wp_login</c>。</summary>
    public static readonly ActionHook<UserSignedIn> SignedIn = new("user.signed-in");

    /// <summary>密码改过之后（自己改、管理员重置、找回密码都算）。相当于 WordPress 的 <c>after_password_reset</c>。</summary>
    public static readonly ActionHook<UserPasswordChanged> PasswordChanged = new("user.password-changed");

    /// <summary>锁定状态变更后（<see cref="IUserDirectory.LockAsync"/> 或 <see cref="IUserDirectory.UnlockAsync"/>）。</summary>
    public static readonly ActionHook<UserLockoutChanged> LockoutChanged = new("user.lockout-changed");

    /// <summary>给后台用户列表声明插件计算列（在用户分页查询前调用）。相当于 WordPress 的 <c>manage_users_columns</c>。</summary>
    public static readonly AsyncFilterHook<IReadOnlyList<UserAdminColumnSet>, UserAdminListContext> AdminColumns = new("user.admin-columns");

    /// <summary>给后台用户列表行与用户编辑页顶栏追加站内快捷操作。相当于 WordPress 的 <c>user_row_actions</c>。</summary>
    public static readonly AsyncFilterHook<IReadOnlyList<UserAdminRowAction>, UserAdminRowActionsArgs> AdminRowActions = new("user.admin-row-actions");

    /// <summary>给后台用户列表声明插件分组筛选（在用户分页查询前调用）。相当于 WordPress 的 <c>restrict_manage_users</c>。</summary>
    public static readonly AsyncFilterHook<IReadOnlyList<UserAdminFilterGroup>, UserAdminListContext> AdminFilters = new("user.admin-filters");
}

/// <summary>用户的读写入口（19「用户数据」）。插件不直接碰 Identity 的表。请求作用域服务。</summary>
public interface IUserDirectory
{
    /// <summary>保存（新建或修改）：校验登录名、邮箱、密码（新建）、slug 唯一、字段；<c>User.Saving</c>（可否决）；角色按 <see cref="UserDraft.Roles"/> 整体设置。</summary>
    /// <param name="draft">草稿。</param>
    /// <param name="password">新用户的密码；修改时忽略（改密码用 <see cref="SetPasswordAsync"/>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<UserSaveResult> SaveAsync(UserDraft draft, string? password = null, CancellationToken cancellationToken = default);

    /// <summary>按 ID 读取。</summary>
    /// <param name="id">用户 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>用户；不存在为 <see langword="null"/>。</returns>
    Task<User?> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>按登录名读取（不区分大小写）。</summary>
    /// <param name="userName">登录名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>用户；不存在为 <see langword="null"/>。</returns>
    Task<User?> FindByNameAsync(string userName, CancellationToken cancellationToken = default);

    /// <summary>按邮箱读取（不区分大小写）。</summary>
    /// <param name="email">邮箱。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>用户；不存在为 <see langword="null"/>。</returns>
    Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken = default);

    /// <summary>按 slug 读取。</summary>
    /// <param name="slug">slug。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>用户；不存在为 <see langword="null"/>。</returns>
    Task<User?> FindBySlugAsync(string slug, CancellationToken cancellationToken = default);

    /// <summary>一批用户（列表页取作者）。</summary>
    /// <param name="ids">用户 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>ID → 用户；不存在的不在结果里。</returns>
    Task<IReadOnlyDictionary<long, User>> ForIdsAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default);

    /// <summary>查询一页。</summary>
    /// <param name="query">查询。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果页。</returns>
    Task<UserPage> QueryAsync(UserQuery query, CancellationToken cancellationToken = default);

    /// <summary>按查询条件统计用户总数（忽略分页与排序）。</summary>
    /// <param name="query">查询条件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>匹配的用户总数。</returns>
    async Task<int> CountAsync(UserQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return (await QueryAsync(query.Paged(1, 1), cancellationToken)).Total;
    }

    /// <summary>批量统计各角色下的用户数（同一用户有多个角色时各自计入）。</summary>
    /// <param name="roles">要统计的角色列表。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>角色 ID 到用户数的映射。</returns>
    async Task<IReadOnlyDictionary<long, int>> CountByRoleAsync(IReadOnlyList<Role> roles, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var counts = new Dictionary<long, int>(roles.Count);
        foreach (var role in roles)
        {
            counts[role.Id] = await CountAsync(new UserQuery { Role = role.Name }, cancellationToken);
        }

        return counts;
    }

    /// <summary>整体设置角色，触发 <c>User.RolesChanged</c>。</summary>
    /// <param name="id">用户 ID。</param>
    /// <param name="roles">角色名；必须都已存在。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<UserSaveResult> SetRolesAsync(long id, IReadOnlyList<string> roles, CancellationToken cancellationToken = default);

    /// <summary>改密码（按 Identity 的密码规则校验）。</summary>
    /// <param name="id">用户 ID。</param>
    /// <param name="password">新密码。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<UserSaveResult> SetPasswordAsync(long id, string password, CancellationToken cancellationToken = default);

    /// <summary>给「找回密码」签一个一次性令牌（Identity 的密码重置令牌，默认一天内有效；改过密码或再签一次都会让旧的失效）。</summary>
    /// <param name="id">用户 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>令牌；用户不存在为 <see langword="null"/>。</returns>
    Task<string?> CreatePasswordResetTokenAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>不消费令牌地确认当前用户的重置入口仍有效。实际改密码时会再次验证。</summary>
    /// <param name="id">用户 ID。</param>
    /// <param name="token">密码重置令牌。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>令牌可用于重置时为 <see langword="true"/>。</returns>
    Task<bool> VerifyPasswordResetTokenAsync(long id, string token, CancellationToken cancellationToken = default);

    /// <summary>用「找回密码」的令牌改密码：令牌不对或过期算拒绝（信息里说明），改成后安全戳更新、所有会话失效。</summary>
    /// <param name="id">用户 ID。</param>
    /// <param name="token">令牌。</param>
    /// <param name="password">新密码。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<UserSaveResult> ResetPasswordAsync(long id, string token, string password, CancellationToken cancellationToken = default);

    /// <summary>核对登录名（或邮箱）与密码。</summary>
    /// <param name="userNameOrEmail">登录名或邮箱。</param>
    /// <param name="password">密码。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>核对通过的用户；否则为 <see langword="null"/>。</returns>
    Task<User?> CheckPasswordAsync(string userNameOrEmail, string password, CancellationToken cancellationToken = default);

    /// <summary>删除用户：内容转给另一个用户，或 <paramref name="reassignTo"/> 为空时作者清空。触发 <c>User.Deleted</c>。</summary>
    /// <param name="id">用户 ID。</param>
    /// <param name="reassignTo">接收内容的用户 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    Task<bool> DeleteAsync(long id, long? reassignTo = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 锁定用户至指定 UTC 时间，立即使其登录、Cookie 会话、OAuth 与个人访问令牌全部失效；到期后自动恢复。
    /// <paramref name="until"/> 为 <see langword="null"/> 表示永久锁定（内部使用跨库安全的远期 UTC 哨兵时间）；
    /// 非空时转换为 UTC，带亚秒时按整秒向上对齐，超过安全上界时钳制至该上界；与当前有效锁定状态完全一致时幂等成功且不重复触发钩子。
    /// </summary>
    /// <param name="id">用户 ID。</param>
    /// <param name="until">锁定截止时间（必须晚于当前时间）；<see langword="null"/> 表示永久锁定。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>用户存在并已锁定为 <see langword="true"/>；用户不存在为 <see langword="false"/>。</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="until"/> 不晚于当前时间，或无法产生有效未来锁定时抛出。</exception>
    /// <exception cref="UserConflictException">并发修改冲突时抛出。</exception>
    /// <exception cref="UserException">底层账户持久化失败时抛出。</exception>
    Task<bool> LockAsync(long id, DateTimeOffset? until = null, CancellationToken cancellationToken = default);

    /// <summary>解锁：清掉锁定时间与登录失败计数（<see cref="User.IsLockedOut"/> 变回 <see langword="false"/>）。已经没锁定的也算成功。</summary>
    /// <param name="id">用户 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>用户存在并已解锁为 <see langword="true"/>；不存在为 <see langword="false"/>。</returns>
    Task<bool> UnlockAsync(long id, CancellationToken cancellationToken = default);
}

/// <summary>统一交互式登录签发服务：签发认证 Cookie、记录最后登录时间与 IP，并触发 <see cref="UserHooks.SignedIn"/>。请求作用域。</summary>
public interface IUserSignInService
{
    /// <summary>为已通过身份验证的用户签发交互式登录会话。</summary>
    /// <param name="http">当前 HTTP 请求上下文。</param>
    /// <param name="user">已通过身份验证的用户。</param>
    /// <param name="persistent">是否签发持久登录 Cookie。</param>
    /// <param name="method">登录方式，默认 <see cref="SignInMethods.Cookie"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    Task SignInAsync(HttpContext http, User user, bool persistent = false, string method = SignInMethods.Cookie, CancellationToken cancellationToken = default);
}

/// <summary>外部历史密码格式校验注册表（按非 Base64 前缀唯一路由，核验通过后由核心原地升级为标准哈希）。</summary>
public interface IPasswordHashVerifierRegistry : IRegistry
{
    /// <summary>登记一种历史密码格式的核验器。前缀须非空无空白、首字符不能为 Base64 字符（A-Z、a-z、0-9、+、/、=），且不得与已登记前缀重复或互为前缀。</summary>
    /// <param name="prefix">格式前缀，如 <c>$P$</c>、<c>$wp$2y$</c>。</param>
    /// <param name="verify">核验委托：入参为 <c>(storedHash, password)</c>，返回是否匹配。</param>
    void Add(string prefix, Func<string, string, bool> verify);
}
