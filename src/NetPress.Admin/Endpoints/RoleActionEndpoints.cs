using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 角色与能力页（35 P14）的表单动作：<c>POST /admin/_actions/roles</c>，做完写闪存 cookie、302 回页面。
/// 字段：<c>action</c>（<c>save</c> / <c>create</c> / <c>copy</c> / <c>delete</c>）、<c>role</c>（动作作用的角色）、
/// <c>capabilities</c>（保存时勾选的能力，多值）、<c>name</c> 与 <c>label</c>（新建 / 复制）、
/// <c>reassignTo</c>（删除时把用户转到哪个角色）、<c>confirm</c>（危险确认）、<c>returnUrl</c>、防伪令牌。
/// 保存按差集授予 / 收回；没注册的能力（停用插件留下的）不参与差集；管理员角色的 <c>site:*</c> 与 <c>users:promote</c> 去不掉。
/// </summary>
public static class RoleActionEndpoints
{
    /// <summary>角色动作的地址。</summary>
    public const string RolesPath = "/admin/_actions/roles";

    /// <summary>角色页的地址（动作做完回这里）。</summary>
    public const string ListPath = AdminPaths.Roles;

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(RolesPath, RolesAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task RolesAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IRoleDirectory roles,
        IUserDirectory users,
        ICapabilityRegistry capabilities,
        ICapabilityChecker checker,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? ListPath;
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            AdminFlash.Error(http.Response, "表单已过期，请重试。");
            http.Response.Redirect(returnUrl);
            return;
        }

        if (!await checker.HasAsync(http.User, Capabilities.UsersPromote, cancellationToken))
        {
            AdminFlash.Error(http.Response, "没有权限管理角色。");
            http.Response.Redirect(returnUrl);
            return;
        }

        var redirect = form["action"].ToString() switch
        {
            "save" => await SaveAsync(http, form, roles, capabilities, cancellationToken),
            "create" => await CreateAsync(http, form, roles, capabilities, cancellationToken),
            "copy" => await CreateAsync(http, form, roles, capabilities, cancellationToken),
            "delete" => await DeleteAsync(http, form, roles, users, cancellationToken),
            _ => Unknown(http),
        };

        http.Response.Redirect(redirect is null ? returnUrl : Select(returnUrl, redirect));
    }

    private static string? Unknown(HttpContext http)
    {
        AdminFlash.Error(http.Response, "不认识的操作。");
        return null;
    }

    private static async Task<string?> SaveAsync(HttpContext http, IFormCollection form, IRoleDirectory roles, ICapabilityRegistry capabilities, CancellationToken cancellationToken)
    {
        if (await roles.FindAsync(form["role"].ToString(), cancellationToken) is not { } role)
        {
            AdminFlash.Error(http.Response, "这个角色已不存在。");
            return null;
        }

        var wanted = new HashSet<string>(form["capabilities"].Where(static v => v is not null).Select(static v => v!).Where(capabilities.Contains), StringComparer.Ordinal);
        if (RoleListService.AdministratorLocks.Any(c => RoleListService.IsLocked(role.Name, c) && capabilities.Contains(c) && !wanted.Contains(c)))
        {
            AdminFlash.Error(http.Response, "管理员的站点与角色能力不能去掉。");
            return null;
        }

        // 没注册的能力（停用插件留下的）不参与差集，保持不动
        var current = new HashSet<string>(role.Capabilities.Where(capabilities.Contains), StringComparer.Ordinal);
        string[] grant = [.. wanted.Except(current, StringComparer.Ordinal)];
        string[] revoke = [.. current.Except(wanted, StringComparer.Ordinal)];
        if (grant.Length > 0)
        {
            await roles.GrantAsync(role.Name, grant, cancellationToken);
        }

        if (revoke.Length > 0)
        {
            await roles.RevokeAsync(role.Name, revoke, cancellationToken);
        }

        AdminFlash.Success(http.Response, grant.Length + revoke.Length == 0 ? "没有改动。" : $"已保存「{role.Label}」的能力。");
        return role.Name;
    }

    private static async Task<string?> CreateAsync(HttpContext http, IFormCollection form, IRoleDirectory roles, ICapabilityRegistry capabilities, CancellationToken cancellationToken)
    {
        var name = form["name"].ToString().Trim();
        var label = form["label"].ToString().Trim();
        if (label.Length == 0)
        {
            AdminFlash.Error(http.Response, "先填显示名。");
            return null;
        }

        if (!RoleNames.IsValid(name))
        {
            AdminFlash.Error(http.Response, "角色名要以小写字母开头，只能含小写字母、数字、连字符。");
            return null;
        }

        if (await roles.FindAsync(name, cancellationToken) is not null)
        {
            AdminFlash.Error(http.Response, "这个角色名已被占用。");
            return null;
        }

        IReadOnlyList<string> granted = [];
        if (form["copyFrom"].ToString() is { Length: > 0 } source)
        {
            if (await roles.FindAsync(source, cancellationToken) is not { } copied)
            {
                AdminFlash.Error(http.Response, "要复制的角色已不存在。");
                return null;
            }

            granted = [.. copied.Capabilities.Where(capabilities.Contains)];
        }

        var role = await roles.CreateAsync(name, label, granted, cancellationToken);
        AdminFlash.Success(http.Response, $"已新建角色「{role.Label}」。");
        return role.Name;
    }

    private static async Task<string?> DeleteAsync(HttpContext http, IFormCollection form, IRoleDirectory roles, IUserDirectory users, CancellationToken cancellationToken)
    {
        var name = form["role"].ToString();
        if (await roles.FindAsync(name, cancellationToken) is not { } role)
        {
            AdminFlash.Error(http.Response, "这个角色已不存在。");
            return null;
        }

        if (role.IsCore)
        {
            AdminFlash.Error(http.Response, "预置角色不能删。");
            return null;
        }

        if (!IsChecked(form["confirm"].ToString()))
        {
            AdminFlash.Error(http.Response, "请勾选确认。");
            return null;
        }

        var members = await users.QueryAsync(new UserQuery { Role = role.Name, Page = 1, PageSize = UserQuery.MaxPageSize }, cancellationToken);
        if (members.Total > 0)
        {
            var target = form["reassignTo"].ToString();
            if (target.Length == 0 || target == role.Name || await roles.FindAsync(target, cancellationToken) is null)
            {
                AdminFlash.Error(http.Response, "先选把用户转到哪个角色。");
                return null;
            }

            foreach (var member in members.Items)
            {
                var result = await users.SetRolesAsync(member.Id, Moved(member.Roles, role.Name, target), cancellationToken);
                if (result.Vetoed)
                {
                    AdminFlash.Error(http.Response, "没有转移用户，角色未删除。");
                    return null;
                }
            }
        }

        await roles.DeleteAsync(role.Name, cancellationToken);
        AdminFlash.Success(http.Response, $"已删除角色「{role.Label}」。");
        return null;
    }

    /// <summary>把一位用户的角色里的 <paramref name="from"/> 换成 <paramref name="to"/>。</summary>
    /// <param name="roles">现有角色。</param>
    /// <param name="from">要去掉的角色。</param>
    /// <param name="to">要加上的角色。</param>
    /// <returns>新的角色列表。</returns>
    internal static string[] Moved(IReadOnlyList<string> roles, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(roles);
        return [.. roles.Where(r => r != from).Append(to).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>回跳地址换成选中某个角色（新建完就停在新角色上）。</summary>
    private static string Select(string returnUrl, string role) =>
        ListQuery.Parse(ListQuery.Parse(returnUrl).Without(["new", "copy", "delete"])).With("role", role);

    private static bool IsChecked(string value) =>
        value is "1" or "on" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}
