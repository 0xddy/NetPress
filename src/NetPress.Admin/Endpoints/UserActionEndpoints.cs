using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Localization;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 用户列表页（35 P12，照 WordPress users.php）的表单动作：<c>POST /admin/_actions/users</c>，做完写闪存 cookie、302 回列表。
/// <list type="bullet">
/// <item>批量「删除」（<c>action=delete</c> + <c>ids</c>，没有 <c>confirm</c>）：去删除确认页 <c>/admin/users?delete=1,2</c>（照 users.php?action=delete）。</item>
/// <item>确认删除（<c>action=delete</c> + <c>ids</c>（或旧的单个 <c>id</c>）+ <c>reassignTo</c> + <c>confirm=1</c>）：删用户必须指定内容接收者，当前用户跳过。</item>
/// <item>「将角色变更为…」+「更改」（<c>changeit=1</c> + <c>newRole</c> + <c>ids</c>）：要 <c>users:promote</c>；角色换成那一个（<c>none</c> 是没有角色），自己的不改。</item>
/// </list>
/// 另有 <c>returnUrl</c>、防伪令牌。
/// </summary>
public static class UserActionEndpoints
{
    /// <summary>用户动作的地址。</summary>
    public const string UsersPath = "/admin/_actions/users";

    /// <summary>用户列表的地址（动作做完回这里）。</summary>
    public const string ListPath = "/admin/users";

    /// <summary>「—这个站点没有任何用户角色—」的值。</summary>
    public const string NoRole = "none";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(UsersPath, UsersAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task UsersAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IUserDirectory users,
        IRoleDirectory roles,
        ICapabilityChecker checker,
        ICurrentUser current,
        ITranslator translator,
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
            AdminFlash.Error(http.Response, translator["表单已过期，请重试。"]);
            http.Response.Redirect(returnUrl);
            return;
        }

        var ids = Ids(form);
        if (form["changeit"].Count > 0)
        {
            await PromoteAsync(http, form, ids, users, roles, checker, current, translator, cancellationToken);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (form["action"].ToString() is not "delete")
        {
            AdminFlash.Error(http.Response, translator["不认识的操作。"]);
            http.Response.Redirect(returnUrl);
            return;
        }

        if (!IsChecked(form["confirm"].ToString()))
        {
            // 批量「删除」：先去确认页（选内容归属给谁）
            if (ids.Count == 0)
            {
                AdminFlash.Error(http.Response, translator["没有选中任何项。"]);
                http.Response.Redirect(returnUrl);
                return;
            }

            http.Response.Redirect(ListQuery.Parse(returnUrl).With("delete", string.Join(',', ids.Select(static id => id.ToString(CultureInfo.InvariantCulture))), resetPage: false));
            return;
        }

        await DeleteAsync(http, form, ids, users, checker, current, translator, cancellationToken);
        http.Response.Redirect(returnUrl);
    }

    private static List<long> Ids(IFormCollection form)
    {
        var ids = new List<long>();
        foreach (var raw in form["ids"].Concat(form["id"]))
        {
            if (TryId(raw, out var id) && !ids.Contains(id))
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    /// <summary>「将角色变更为…」：照 users.php 的 promote——没选角色或没勾人由页面脚本先拦；自己的角色不改（WordPress 是不许改成管不了用户的角色）。</summary>
    private static async Task PromoteAsync(HttpContext http, IFormCollection form, List<long> ids, IUserDirectory users, IRoleDirectory roles, ICapabilityChecker checker, ICurrentUser current, ITranslator translator, CancellationToken cancellationToken)
    {
        if (!await checker.HasAsync(http.User, Capabilities.UsersPromote, cancellationToken))
        {
            AdminFlash.Error(http.Response, translator["没有权限改角色。"]);
            return;
        }

        var role = form["newRole"].ToString();
        if (role.Length == 0 || (role != NoRole && await roles.FindAsync(role, cancellationToken) is null))
        {
            AdminFlash.Error(http.Response, translator["抱歉，您不能将此角色给予用户。"]);
            return;
        }

        if (ids.Count == 0)
        {
            AdminFlash.Error(http.Response, translator["请为此操作选择至少一个项目。"]);
            return;
        }

        var changed = 0;
        var self = false;
        foreach (var id in ids)
        {
            if (id == current.Id)
            {
                self = true;
                continue;
            }

            try
            {
                var result = await users.SetRolesAsync(id, role == NoRole ? [] : [role], cancellationToken);
                if (!result.Vetoed)
                {
                    changed++;
                }
            }
            catch (UserNotFoundException)
            {
                // 已经不在了：跳过
            }
        }

        if (self)
        {
            AdminFlash.Error(http.Response, changed > 0 ? translator["不能改自己的角色；其他用户的角色已更改。"] : translator["不能改自己的角色。"]);
        }
        else if (changed > 0)
        {
            AdminFlash.Success(http.Response, translator["角色已改变。"]);
        }
        else
        {
            AdminFlash.Error(http.Response, translator["没有改成这些角色。"]);
        }
    }

    private static async Task DeleteAsync(
        HttpContext http,
        IFormCollection form,
        List<long> ids,
        IUserDirectory users,
        ICapabilityChecker checker,
        ICurrentUser current,
        ITranslator translator,
        CancellationToken cancellationToken)
    {
        if (!await checker.HasAsync(http.User, Capabilities.UsersDelete, cancellationToken))
        {
            AdminFlash.Error(http.Response, translator["没有权限删除用户。"]);
            return;
        }

        if (ids.Count == 0)
        {
            AdminFlash.Error(http.Response, translator["没有选中任何项。"]);
            return;
        }

        // 当前用户不会被删除（照 users.php：从名单里去掉，其余照删）
        var targets = ids.Where(id => id != current.Id).ToList();
        if (targets.Count == 0)
        {
            AdminFlash.Error(http.Response, translator["不能删除自己。"]);
            return;
        }

        if (!TryId(form["reassignTo"].ToString(), out var reassignTo) || targets.Contains(reassignTo))
        {
            AdminFlash.Error(http.Response, translator["先选接收内容的用户。"]);
            return;
        }

        var deleted = new List<string>();
        var failed = 0;
        foreach (var id in targets)
        {
            var user = await users.GetAsync(id, cancellationToken);
            if (user is null)
            {
                failed++;
                continue;
            }

            try
            {
                if (await users.DeleteAsync(id, reassignTo, cancellationToken))
                {
                    deleted.Add(user.DisplayName);
                }
                else
                {
                    failed++;
                }
            }
            catch (UserNotFoundException)
            {
                AdminFlash.Error(http.Response, translator["接收内容的用户已不存在。"]);
                return;
            }
            catch (UserException)
            {
                failed++;
            }
        }

        if (deleted.Count == 0)
        {
            AdminFlash.Error(http.Response, failed == 1 ? translator["这个用户已不存在。"] : translator["没有删除这些用户。"]);
        }
        else if (deleted.Count == 1 && failed == 0)
        {
            AdminFlash.Success(http.Response, translator["已删除用户「{0}」。", deleted[0]]);
        }
        else
        {
            AdminFlash.Success(http.Response, translator["已删除 {0} 个用户。", deleted.Count.ToString(CultureInfo.InvariantCulture)]);
        }
    }

    private static bool TryId(string? value, out long id) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && id > 0;

    private static bool IsChecked(string value) =>
        value is "1" or "on" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}
