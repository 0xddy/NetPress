using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 用户列表页（35 P12）的表单动作：<c>POST /admin/_actions/users</c>，做完写闪存 cookie、302 回列表。
/// 字段：<c>action</c>（目前只有 <c>delete</c>）、<c>id</c>、<c>reassignTo</c>（内容接收者，必填）、<c>confirm</c>（危险确认）、
/// <c>returnUrl</c>、防伪令牌。删用户必须指定接收者、不能删自己（35 §D P12 / P13）；没有批量端点。
/// </summary>
public static class UserActionEndpoints
{
    /// <summary>用户动作的地址。</summary>
    public const string UsersPath = "/admin/_actions/users";

    /// <summary>用户列表的地址（动作做完回这里）。</summary>
    public const string ListPath = "/admin/users";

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
        ICapabilityChecker checker,
        ICurrentUser current,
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

        if (form["action"].ToString() is not "delete")
        {
            AdminFlash.Error(http.Response, "不认识的操作。");
            http.Response.Redirect(returnUrl);
            return;
        }

        await DeleteAsync(http, form, users, checker, current, cancellationToken);
        http.Response.Redirect(returnUrl);
    }

    private static async Task DeleteAsync(
        HttpContext http,
        IFormCollection form,
        IUserDirectory users,
        ICapabilityChecker checker,
        ICurrentUser current,
        CancellationToken cancellationToken)
    {
        if (!await checker.HasAsync(http.User, Capabilities.UsersDelete, cancellationToken))
        {
            AdminFlash.Error(http.Response, "没有权限删除用户。");
            return;
        }

        if (!TryId(form["id"].ToString(), out var id))
        {
            AdminFlash.Error(http.Response, "没有选中任何项。");
            return;
        }

        if (current.Id == id)
        {
            AdminFlash.Error(http.Response, "不能删除自己。");
            return;
        }

        if (!TryId(form["reassignTo"].ToString(), out var reassignTo) || reassignTo == id)
        {
            AdminFlash.Error(http.Response, "先选接收内容的用户。");
            return;
        }

        if (!IsChecked(form["confirm"].ToString()))
        {
            AdminFlash.Error(http.Response, "请勾选确认。");
            return;
        }

        var user = await users.GetAsync(id, cancellationToken);
        if (user is null)
        {
            AdminFlash.Error(http.Response, "这个用户已不存在。");
            return;
        }

        try
        {
            if (await users.DeleteAsync(id, reassignTo, cancellationToken))
            {
                AdminFlash.Success(http.Response, $"已删除用户「{user.DisplayName}」。");
            }
            else
            {
                AdminFlash.Error(http.Response, "这个用户已不存在。");
            }
        }
        catch (UserNotFoundException)
        {
            AdminFlash.Error(http.Response, "接收内容的用户已不存在。");
        }
        catch (UserException)
        {
            AdminFlash.Error(http.Response, "没有删除这个用户。");
        }
    }

    private static bool TryId(string? value, out long id) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && id > 0;

    private static bool IsChecked(string value) =>
        value is "1" or "on" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}
