using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Admin.Services;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 我的账户页（35 P15）里的纯动作：<c>POST /admin/_actions/account</c>，做完写闪存 cookie、302 回账户页。
/// 字段：<c>action</c>（目前只有 <c>revoke:{令牌 ID}</c>）、<c>returnUrl</c>、防伪令牌。只能吊销自己的令牌。
/// 资料、改密码、新建令牌是页面上的命名表单（失败要带回用户填的值），不走这里。
/// </summary>
public static class AccountActionEndpoints
{
    /// <summary>动作端点的地址。</summary>
    public const string Path = "/admin/_actions/account";

    /// <summary>吊销动作的前缀：<c>revoke:{令牌 ID}</c>。</summary>
    public const string Revoke = "revoke:";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(Path, PostAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task PostAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IAccessTokenService tokens,
        ICurrentUser current,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true || current.Id is not { } userId)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? AdminPaths.Account;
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

        var action = form["action"].ToString();
        if (!action.StartsWith(Revoke, StringComparison.Ordinal))
        {
            AdminFlash.Error(http.Response, "不认识的操作。");
            http.Response.Redirect(returnUrl);
            return;
        }

        if (!long.TryParse(action[Revoke.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0)
        {
            AdminFlash.Error(http.Response, "没有选中任何项。");
            http.Response.Redirect(returnUrl);
            return;
        }

        if (await tokens.RevokeAsync(id, userId, cancellationToken))
        {
            AdminFlash.Success(http.Response, "已吊销令牌。");
        }
        else
        {
            AdminFlash.Error(http.Response, "这个令牌已不存在。");
        }

        http.Response.Redirect(returnUrl);
    }
}
