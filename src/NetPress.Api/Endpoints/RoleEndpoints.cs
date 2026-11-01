using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Contents;
using NetPress.Kernel.Shells;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/roles</c> 与 <c>/api/v1/capabilities</c>（35 P14）：角色的增删改与能力注册表的分组读取，都要 <see cref="Capabilities.UsersPromote"/>。
/// 角色是能力集合（19「角色」）：核心角色不能删；管理员角色的 <c>site:*</c> 与 <see cref="Capabilities.UsersPromote"/> 不能去掉（防把自己锁在外面）；
/// 停用插件留下的能力不在注册表里，改能力时保持不动。
/// </summary>
public static class RoleEndpoints
{
    /// <summary>管理员角色里不能去掉的能力：站点管理四项与改角色（去掉就再也进不来改回去）。</summary>
    public static IReadOnlyList<string> AdministratorLocks { get; } =
    [
        Capabilities.SiteSettings,
        Capabilities.SiteThemes,
        Capabilities.SitePlugins,
        Capabilities.SiteDiagnostics,
        Capabilities.UsersPromote,
    ];

    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var roles = api.MapGroup("/roles").WithTags("角色").RequireCapability(Capabilities.UsersPromote);  // i18n: ignore
        roles.MapGet("/", ListAsync).WithName("ListRoles").WithSummary("全部角色：能力与在这个角色里的用户数");  // i18n: ignore
        roles.MapPost("/", CreateAsync).WithName("CreateRole").WithSummary("新建角色；copyFrom 给了就复制那个角色的能力");  // i18n: ignore
        roles.MapPut("/{name}", UpdateAsync).WithName("UpdateRole").WithSummary("改角色能力：按差集授予与收回；没注册的能力保持不动；管理员的 site:* 与 users:promote 不能去掉");  // i18n: ignore
        roles.MapDelete("/{name}", DeleteAsync).WithName("DeleteRole").WithSummary("删除非核心角色；角色里有用户时必须给 reassignTo 把他们转到另一个角色");  // i18n: ignore

        var capabilities = api.MapGroup("/capabilities").WithTags("角色").RequireCapability(Capabilities.UsersPromote);  // i18n: ignore
        capabilities.MapGet("/", ListCapabilities).WithName("ListCapabilities").WithSummary("能力注册表，按内容类型、分类法、媒体与评论、用户、站点、插件分组");  // i18n: ignore
    }

    /// <summary>能力注册表按后台矩阵的分节分组：内容类型（共用能力组的只出一组）、分类法、媒体与评论、用户、站点、插件登记的。</summary>
    /// <param name="capabilities">能力注册表。</param>
    /// <param name="types">内容类型注册表（取每组的显示名与来源插件）。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>分组。</returns>
    public static IReadOnlyList<CapabilityGroupResponse> Group(ICapabilityRegistry capabilities, IContentTypeRegistry types, IStringLocalizer translator)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(types);
        var groups = new List<CapabilityGroupResponse>();
        var taken = new HashSet<string>(StringComparer.Ordinal);

        // 内容类型：一个能力组一节（共用能力组的类型合在一起），节名用第一个声明它的类型的显示名
        foreach (var type in types.All)
        {
            var key = type.EffectiveCapabilityType;
            if (groups.Exists(g => g.Id == "content:" + key))
            {
                continue;
            }

            var items = Definitions(capabilities, translator, capabilities.ForContentType(type.Name), taken);
            if (items.Count > 0)
            {
                groups.Add(new CapabilityGroupResponse(
                    "content:" + key,
                    type.Label.Length > 0 ? translator[type.Label] : key,
                    $"content:{key}:*",
                    items[0].PluginId,
                    items));
            }
        }

        Add(groups, "taxonomy", translator["RoleList.CategoriesAndTags"], "terms:*", Rest(capabilities, translator, taken, static n => n.StartsWith("terms:", StringComparison.Ordinal)));
        Add(groups, "content-safety", translator["RoleList.MediaCommentsAndContentSecurity"], null, Definitions(capabilities, translator, [Capabilities.MediaUpload, Capabilities.CommentsModerate, Capabilities.HtmlUnfiltered], taken));
        Add(groups, "users", translator["PatternsPanel.User"], "users:*", Rest(capabilities, translator, taken, static n => n.StartsWith("users:", StringComparison.Ordinal)));
        Add(groups, "site", translator["AccountPage.Site"], "site:*", Rest(capabilities, translator, taken, static n => n.StartsWith("site:", StringComparison.Ordinal)));

        // 剩下的按登记它的插件分组；核心漏下的（新加的核心能力）归到「其它」
        foreach (var byPlugin in capabilities.All.Where(d => !taken.Contains(d.Name)).GroupBy(static d => d.PluginId, StringComparer.Ordinal))
        {
            var core = byPlugin.Key.Length == 0 || byPlugin.Key == RegistrySet.CorePluginId;
            Add(groups, core ? "other" : "plugin:" + byPlugin.Key, core ? translator["RoleList.Other"] : byPlugin.Key, null, Definitions(capabilities, translator, [.. byPlugin.Select(static d => d.Name)], taken));
        }

        return groups;
    }

    private static void Add(List<CapabilityGroupResponse> groups, string id, string label, string? prefix, List<CapabilityResponse> items)
    {
        if (items.Count > 0)
        {
            groups.Add(new CapabilityGroupResponse(id, label, prefix, items[0].PluginId, items));
        }
    }

    private static List<CapabilityResponse> Rest(ICapabilityRegistry capabilities, IStringLocalizer translator, HashSet<string> taken, Func<string, bool> match) =>
        Definitions(capabilities, translator, [.. capabilities.All.Where(d => match(d.Name)).Select(static d => d.Name)], taken);

    private static List<CapabilityResponse> Definitions(ICapabilityRegistry capabilities, IStringLocalizer translator, IReadOnlyList<string> names, HashSet<string> taken)
    {
        var items = new List<CapabilityResponse>(names.Count);
        foreach (var name in names)
        {
            if (capabilities.Find(name) is { } definition && taken.Add(name))
            {
                items.Add(new CapabilityResponse(definition.Name, capabilities.GetDescription(definition.Name, translator), definition.DefaultRoles, definition.PluginId));
            }
        }

        return items;
    }

    private static async Task<IResult> ListAsync(IRoleDirectory roles, IUserDirectory users, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var all = await roles.AllAsync(cancellationToken);
        var result = new List<RoleResponse>(all.Count);
        foreach (var role in all)
        {
            result.Add(new RoleResponse(role.Name, role.IsCore ? translator[role.Label] : role.Label, role.IsCore, role.Capabilities, await CountAsync(users, role.Name, cancellationToken)));
        }

        return Results.Ok(result.ToArray());
    }

    private static IResult ListCapabilities(ICapabilityRegistry capabilities, IContentTypeRegistry types, IStringLocalizer translator) =>
        Results.Ok(Group(capabilities, types, translator).ToArray());

    private static async Task<IResult> CreateAsync(RoleCreateRequest body, IRoleDirectory roles, ICapabilityRegistry capabilities, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var name = body.Name?.Trim() ?? "";
        if (!RoleNames.IsValid(name))
        {
            return Problems.Rejected("Role.TheRoleNameIsInvalidItMustStartWithA");
        }

        if (await roles.FindAsync(name, cancellationToken) is not null)
        {
            return Problems.Rejected("Role.RoleAlreadyExists", name);
        }

        var label = body.Label?.Trim();
        if (string.IsNullOrEmpty(label))
        {
            return Problems.Rejected("Role.TheRoleMustHaveADisplayName");
        }

        IReadOnlyList<string> granted;
        if (body.CopyFrom is { Length: > 0 } source)
        {
            if (await roles.FindAsync(source, cancellationToken) is not { } copied)
            {
                return Problems.Rejected("Role.RoleDoesNotExist", source);
            }

            granted = [.. copied.Capabilities.Where(capabilities.Contains)];
        }
        else
        {
            granted = [.. (body.Capabilities ?? []).Where(capabilities.Contains)];
        }

        var role = await roles.CreateAsync(name, label, granted, cancellationToken);
        return Results.Created($"/api/v1/roles/{role.Name}", new RoleResponse(role.Name, role.IsCore ? translator[role.Label] : role.Label, role.IsCore, role.Capabilities, 0));
    }

    private static async Task<IResult> UpdateAsync(
        string name,
        RoleUpdateRequest body,
        IRoleDirectory roles,
        IUserDirectory users,
        ICapabilityRegistry capabilities,
        IStringLocalizer translator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (await roles.FindAsync(name, cancellationToken) is not { } role)
        {
            return Problems.NotFound("Role.RoleDoesNotExist", name);
        }

        var wanted = new HashSet<string>((body.Capabilities ?? []).Where(capabilities.Contains), StringComparer.Ordinal);
        if (role.Name == CoreRoles.Administrator && AdministratorLocks.Where(capabilities.Contains).FirstOrDefault(c => !wanted.Contains(c)) is { } locked)
        {
            return Problems.Rejected("Role.CannotBeRemovedFromTheAdministratorRole", locked);
        }

        // 没注册的能力（停用插件留下的）不参与差集，保持不动
        var current = new HashSet<string>(role.Capabilities.Where(capabilities.Contains), StringComparer.Ordinal);
        string[] grant = [.. wanted.Except(current, StringComparer.Ordinal)];
        string[] revoke = [.. current.Except(wanted, StringComparer.Ordinal)];
        if (grant.Length > 0)
        {
            role = await roles.GrantAsync(role.Name, grant, cancellationToken);
        }

        if (revoke.Length > 0)
        {
            role = await roles.RevokeAsync(role.Name, revoke, cancellationToken);
        }

        return Results.Ok(new RoleResponse(role.Name, role.IsCore ? translator[role.Label] : role.Label, role.IsCore, role.Capabilities, await CountAsync(users, role.Name, cancellationToken)));
    }

    private static async Task<IResult> DeleteAsync(HttpContext http, string name, IRoleDirectory roles, IUserDirectory users, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (CoreRoles.IsCore(name))
        {
            return Problems.Problem(StatusCodes.Status403Forbidden, "Role.CannotBeDeleted", "Role.TheCoreRoleCannotBeDeleted", arguments: [name]);
        }

        if (await roles.FindAsync(name, cancellationToken) is null)
        {
            return Problems.NotFound("Role.RoleDoesNotExist", name);
        }

        var reassignTo = ContentEndpoints.Value(http.Request.Query["reassignTo"]);
        var members = await MembersAsync(users, name, cancellationToken);
        if (members.Count > 0)
        {
            if (reassignTo is null || reassignTo == name)
            {
                return Problems.Rejected("Role.RoleStillHasUsersUseReassignToToSpecifyWhichRole", name, members.Count);
            }

            if (await roles.FindAsync(reassignTo, cancellationToken) is null)
            {
                return Problems.Rejected("Role.RoleDoesNotExist", reassignTo);
            }

            foreach (var member in members)
            {
                var result = await users.SetRolesAsync(member.Id, Moved(member.Roles, name, reassignTo), cancellationToken);
                if (result.Vetoed)
                {
                    return Problems.Rejected(result.Messages);
                }
            }
        }

        return await roles.DeleteAsync(name, cancellationToken) ? Results.NoContent() : Problems.NotFound("Role.RoleDoesNotExist", name);
    }

    /// <summary>把一位用户的角色里的 <paramref name="from"/> 换成 <paramref name="to"/>（已经有 <paramref name="to"/> 的只去掉旧的）。</summary>
    /// <param name="roles">现有角色。</param>
    /// <param name="from">要去掉的角色。</param>
    /// <param name="to">要加上的角色。</param>
    /// <returns>新的角色列表。</returns>
    internal static string[] Moved(IReadOnlyList<string> roles, string from, string to) =>
        [.. roles.Where(r => r != from).Append(to).Distinct(StringComparer.Ordinal)];

    private static async Task<int> CountAsync(IUserDirectory users, string role, CancellationToken cancellationToken) =>
        (await users.QueryAsync(new UserQuery { Role = role, Page = 1, PageSize = 1 }, cancellationToken)).Total;

    private static async Task<List<User>> MembersAsync(IUserDirectory users, string role, CancellationToken cancellationToken)
    {
        var members = new List<User>();
        for (var page = 1; ; page++)
        {
            var result = await users.QueryAsync(new UserQuery { Role = role, Page = page, PageSize = UserQuery.MaxPageSize }, cancellationToken);
            members.AddRange(result.Items);
            if (members.Count >= result.Total || result.Items.Count == 0)
            {
                return members;
            }
        }
    }
}
