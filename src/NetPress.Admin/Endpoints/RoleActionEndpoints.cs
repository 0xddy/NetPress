using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 角色与能力页（35 P14）的表单动作：<c>POST /admin/_actions/roles</c>，做完写闪存 cookie、302 回页面。
/// 字段：<c>action</c>（<c>save</c> / <c>create</c> / <c>copy</c> / <c>delete</c>）、<c>role</c>（动作作用的角色）、
/// <c>capabilities</c>（保存时勾选的能力，多值）、<c>name</c> 与 <c>label</c>（新建 / 复制）、
/// <c>reassignTo</c>（删除时把用户转到哪个角色）、<c>confirm</c>（危险确认）、<c>returnUrl</c>、防伪令牌。
/// 保存按差集授予 / 收回；没注册的能力（停用插件留下的）不参与差集；管理员角色的 <c>site:*</c> 与 <c>users:promote</c> 去不掉。
/// 列表里没有用户的自定义角色「删除」由脚本就地完成（照 WordPress edit-tags.php 删标签的 Ajax）：<c>action=delete</c> + <c>ajax=1</c>，回 JSON
/// <see cref="RoleActionResponse"/>；有用户的要先到确认页选把用户转到哪里。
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
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? ListPath;
        var ajax = form["ajax"].ToString() == "1";
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            if (ajax)
            {
                await JsonAsync(http, new RoleActionResponse { Error = translator["AccountAction.TheFormHasExpiredPleaseRefreshThePage"].Value }, cancellationToken);
                return;
            }

            AdminFlash.Error(http.Response, translator["AdminAction.TheFormHasExpiredPleaseTryAgain"].Value);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (!await checker.HasAsync(http.User, Capabilities.UsersPromote, cancellationToken))
        {
            if (ajax)
            {
                await JsonAsync(http, new RoleActionResponse { Error = translator["RoleAction.SorryYouAreNotAllowedToDoThat"].Value }, cancellationToken);
                return;
            }

            AdminFlash.Error(http.Response, translator["RoleAction.YouDoNotHavePermissionToManageRoles"].Value);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (ajax && form["action"].ToString() == "delete")
        {
            await JsonAsync(http, await DeleteEmptyAsync(form["role"].ToString(), roles, users, translator, cancellationToken), cancellationToken);
            return;
        }

        var redirect = form["action"].ToString() switch
        {
            "save" => await SaveAsync(http, form, roles, capabilities, translator, cancellationToken),
            "create" => await CreateAsync(http, form, roles, capabilities, translator, cancellationToken),
            "copy" => await CreateAsync(http, form, roles, capabilities, translator, cancellationToken),
            "delete" => await DeleteAsync(http, form, roles, users, translator, cancellationToken),
            _ => Unknown(http, translator),
        };

        http.Response.Redirect(redirect is null ? returnUrl : Select(returnUrl, redirect));
    }

    private static string? Unknown(HttpContext http, IStringLocalizer translator)
    {
        AdminFlash.Error(http.Response, translator["AccountAction.UnrecognizedAction"].Value);
        return null;
    }

    private static async Task<string?> SaveAsync(HttpContext http, IFormCollection form, IRoleDirectory roles, ICapabilityRegistry capabilities, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (await roles.FindAsync(form["role"].ToString(), cancellationToken) is not { } role)
        {
            AdminFlash.Error(http.Response, translator["RoleAction.ThisRoleNoLongerExists"].Value);
            return null;
        }

        var wanted = new HashSet<string>(form["capabilities"].Where(static v => v is not null).Select(static v => v!).Where(capabilities.Contains), StringComparer.Ordinal);
        if (RoleListService.AdministratorLocks.Any(c => RoleListService.IsLocked(role.Name, c) && capabilities.Contains(c) && !wanted.Contains(c)))
        {
            AdminFlash.Error(http.Response, translator["RoleAction.TheAdministratorSSiteAndRoleCapabilitiesCannotBeRemoved"].Value);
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

        AdminFlash.Success(http.Response, grant.Length + revoke.Length == 0 ? translator["RoleAction.NoChangesMade"].Value : translator["RoleAction.SavedTheCapabilitiesFor", CoreRoleLabels.Translate(translator, role.Label)].Value);
        return role.Name;
    }

    private static async Task<string?> CreateAsync(HttpContext http, IFormCollection form, IRoleDirectory roles, ICapabilityRegistry capabilities, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var name = form["name"].ToString().Trim();
        var label = form["label"].ToString().Trim();
        if (label.Length == 0)
        {
            AdminFlash.Error(http.Response, translator["RoleAction.EnterADisplayNameFirst"].Value);
            return null;
        }

        if (!RoleNames.IsValid(name))
        {
            AdminFlash.Error(http.Response, translator["RoleAction.ARoleNameMustStartWithALowercaseLetterAnd"].Value);
            return null;
        }

        if (await roles.FindAsync(name, cancellationToken) is not null)
        {
            AdminFlash.Error(http.Response, translator["RoleAction.ThisRoleNameIsAlreadyTaken"].Value);
            return null;
        }

        IReadOnlyList<string> granted = [];
        if (form["copyFrom"].ToString() is { Length: > 0 } source)
        {
            if (await roles.FindAsync(source, cancellationToken) is not { } copied)
            {
                AdminFlash.Error(http.Response, translator["RoleAction.TheRoleToCopyNoLongerExists"].Value);
                return null;
            }

            granted = [.. copied.Capabilities.Where(capabilities.Contains)];
        }

        var role = await roles.CreateAsync(name, label, granted, cancellationToken);
        AdminFlash.Success(http.Response, translator["RoleAction.CreatedTheRole", role.Label].Value);
        return role.Name;
    }

    private static async Task<string?> DeleteAsync(HttpContext http, IFormCollection form, IRoleDirectory roles, IUserDirectory users, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var name = form["role"].ToString();
        if (await roles.FindAsync(name, cancellationToken) is not { } role)
        {
            AdminFlash.Error(http.Response, translator["RoleAction.ThisRoleNoLongerExists"].Value);
            return null;
        }

        if (role.IsCore)
        {
            AdminFlash.Error(http.Response, translator["RoleAction.BuiltInRolesCannotBeDeleted"].Value);
            return null;
        }

        if (!IsChecked(form["confirm"].ToString()))
        {
            AdminFlash.Error(http.Response, translator["PluginAction.PleaseCheckTheConfirmationBox"].Value);
            return null;
        }

        var members = await users.QueryAsync(new UserQuery { Role = role.Name, Page = 1, PageSize = UserQuery.MaxPageSize }, cancellationToken);
        if (members.Total > 0)
        {
            var target = form["reassignTo"].ToString();
            if (target.Length == 0 || target == role.Name || await roles.FindAsync(target, cancellationToken) is null)
            {
                AdminFlash.Error(http.Response, translator["RoleAction.FirstChooseTheRoleToMoveTheUsersTo"].Value);
                return null;
            }

            foreach (var member in members.Items)
            {
                var result = await users.SetRolesAsync(member.Id, Moved(member.Roles, role.Name, target), cancellationToken);
                if (result.Vetoed)
                {
                    AdminFlash.Error(http.Response, translator["RoleAction.NoUsersWereReassignedTheRoleWasNotDeleted"].Value);
                    return null;
                }
            }
        }

        await roles.DeleteAsync(role.Name, cancellationToken);
        AdminFlash.Success(http.Response, translator["RoleAction.DeletedTheRole", CoreRoleLabels.Translate(translator, role.Label)].Value);
        return null;
    }

    /// <summary>就地删一个没有用户的自定义角色（脚本已经 confirm 过）。</summary>
    private static async Task<RoleActionResponse> DeleteEmptyAsync(string name, IRoleDirectory roles, IUserDirectory users, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (await roles.FindAsync(name, cancellationToken) is not { } role)
        {
            return new RoleActionResponse { Error = translator["RoleAction.ThisRoleNoLongerExists"].Value };
        }

        if (role.IsCore)
        {
            return new RoleActionResponse { Error = translator["RoleAction.BuiltInRolesCannotBeDeleted"].Value };
        }

        if ((await users.QueryAsync(new UserQuery { Role = role.Name, Page = 1, PageSize = 1 }, cancellationToken)).Total > 0)
        {
            return new RoleActionResponse { Error = translator["RoleAction.ThereAreStillUsersInThisRoleFirstChooseThe"].Value };
        }

        await roles.DeleteAsync(role.Name, cancellationToken);
        return new RoleActionResponse { Ok = true, Message = translator["RoleAction.DeletedTheRole", CoreRoleLabels.Translate(translator, role.Label)].Value };
    }

    private static Task JsonAsync(HttpContext http, RoleActionResponse body, CancellationToken cancellationToken)
    {
        // 没做成也回 200：脚本按 ok 判断（WordPress 的 admin-ajax 同样回 200）
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.WriteAsJsonAsync(body, RoleActionJsonContext.Default.RoleActionResponse, cancellationToken: cancellationToken);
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

/// <summary>就地删除角色的结果。</summary>
public sealed record RoleActionResponse
{
    /// <summary>做成了没有。</summary>
    public bool Ok { get; init; }

    /// <summary>做成后的一句（读屏播报）。</summary>
    public string? Message { get; init; }

    /// <summary>没做成的原因。</summary>
    public string? Error { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RoleActionResponse))]
internal sealed partial class RoleActionJsonContext : JsonSerializerContext;
