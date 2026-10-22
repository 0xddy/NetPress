using System.Text.RegularExpressions;

namespace NetPress.Users;

/// <summary>核心预置的角色（19「角色」）。</summary>
public static class CoreRoles
{
    /// <summary>管理员：拥有全部已注册的能力。</summary>
    public const string Administrator = "administrator";

    /// <summary>编辑：管理所有内容与术语。</summary>
    public const string Editor = "editor";

    /// <summary>作者：写并发布自己的内容。</summary>
    public const string Author = "author";

    /// <summary>投稿者：写自己的草稿，不能发布。</summary>
    public const string Contributor = "contributor";

    /// <summary>订阅者：只能登录与管理自己的资料。</summary>
    public const string Subscriber = "subscriber";

    /// <summary>全部核心角色，按权限从高到低。</summary>
    public static IReadOnlyList<string> All { get; } = [Administrator, Editor, Author, Contributor, Subscriber];

    /// <summary>是否核心角色。</summary>
    /// <param name="role">角色名。</param>
    /// <returns>是则为 <see langword="true"/>。</returns>
    public static bool IsCore(string role) => All.Contains(role, StringComparer.Ordinal);
}

/// <summary>一个角色：能力集合，存数据库，后台可编辑。</summary>
public sealed record Role
{
    /// <summary>内部主键。</summary>
    public required long Id { get; init; }

    /// <summary>角色名：小写字母开头，只含小写字母、数字、连字符。</summary>
    public required string Name { get; init; }

    /// <summary>显示名。</summary>
    public required string Label { get; init; }

    /// <summary>授予的能力（含已不再注册的；判定时只算注册表里有的）。</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>是否核心预置角色（不能删）。</summary>
    public bool IsCore => CoreRoles.IsCore(Name);
}

/// <summary>角色的读写入口。请求作用域服务。</summary>
public interface IRoleDirectory
{
    /// <summary>全部角色，核心的在前。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>角色。</returns>
    Task<IReadOnlyList<Role>> AllAsync(CancellationToken cancellationToken = default);

    /// <summary>按名读取。</summary>
    /// <param name="name">角色名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>角色；不存在为 <see langword="null"/>。</returns>
    Task<Role?> FindAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>新建角色。</summary>
    /// <param name="name">角色名。</param>
    /// <param name="label">显示名。</param>
    /// <param name="capabilities">初始能力。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>角色。</returns>
    /// <exception cref="ArgumentException">名字不合法或已存在。</exception>
    Task<Role> CreateAsync(string name, string label, IReadOnlyList<string>? capabilities = null, CancellationToken cancellationToken = default);

    /// <summary>授予能力（已有的忽略）。插件通常在 <c>OnActivatedAsync</c> 里调用。</summary>
    /// <param name="role">角色名。</param>
    /// <param name="capabilities">能力。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>更新后的角色。</returns>
    /// <exception cref="KeyNotFoundException">角色不存在。</exception>
    Task<Role> GrantAsync(string role, IReadOnlyList<string> capabilities, CancellationToken cancellationToken = default);

    /// <summary>收回能力（没有的忽略）。</summary>
    /// <param name="role">角色名。</param>
    /// <param name="capabilities">能力。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>更新后的角色。</returns>
    /// <exception cref="KeyNotFoundException">角色不存在。</exception>
    Task<Role> RevokeAsync(string role, IReadOnlyList<string> capabilities, CancellationToken cancellationToken = default);

    /// <summary>删除非核心角色；有用户在该角色里时先把他们移出。</summary>
    /// <param name="name">角色名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    /// <exception cref="InvalidOperationException">核心角色不能删。</exception>
    Task<bool> DeleteAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>确保核心角色存在：缺的建出来并按能力注册表的默认授予；已有的不动。安装与首次使用时调用，幂等。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成任务。</returns>
    Task EnsureCoreRolesAsync(CancellationToken cancellationToken = default);
}

/// <summary>角色名的规则：与内容类型名相同。</summary>
public static partial class RoleNames
{
    /// <summary>是否合法。</summary>
    /// <param name="name">角色名。</param>
    /// <returns>合法为 <see langword="true"/>。</returns>
    public static bool IsValid([NotNullWhen(true)] string? name) => name is not null && name.Length <= 50 && Pattern().IsMatch(name);

    [GeneratedRegex("^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
