using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NetPress.Rendering;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>前台账户页面：<c>/account/login</c>（GET 渲染模板 <c>account-login</c>，POST 表单登录）、<c>/account/logout</c>（POST）、<c>/account/denied</c>。主题可整体覆盖模板。</summary>
public static class AccountPages
{
    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var account = endpoints.MapGroup("/account").WithTags("账户页面").ExcludeFromDescription();
        account.MapGet("/login", LoginPageAsync);
        account.MapPost("/login", LoginAsync).DisableAntiforgery();
        account.MapPost("/logout", LogoutAsync).DisableAntiforgery();
        account.MapGet("/denied", DeniedAsync);
    }

    private static Task LoginPageAsync(HttpContext http, IPageRenderer renderer, CancellationToken cancellationToken)
    {
        var returnUrl = LocalUrl(http.Request.Query["returnUrl"].ToString());
        if (http.User.Identity?.IsAuthenticated == true)
        {
            http.Response.Redirect(returnUrl ?? "/");
            return Task.CompletedTask;
        }

        return renderer.RenderPageAsync(http, "account-login", Data(null, returnUrl, null), StatusCodes.Status200OK, cancellationToken);
    }

    private static async Task LoginAsync(HttpContext http, IAntiforgery antiforgery, IUserDirectory users, IPageRenderer renderer, CancellationToken cancellationToken)
    {
        var form = await http.Request.ReadFormAsync(cancellationToken);
        var userName = form["userName"].ToString().Trim();
        var returnUrl = LocalUrl(form["returnUrl"].ToString());
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            await renderer.RenderPageAsync(http, "account-login", Data("表单已过期，请重试", returnUrl, userName), StatusCodes.Status400BadRequest, cancellationToken);
            return;
        }

        var user = string.IsNullOrEmpty(userName) ? null : await users.CheckPasswordAsync(userName, form["password"].ToString(), cancellationToken);
        if (user is null)
        {
            // 后台登录页（/admin/login）用同一个端点提交；失败回到它自己带着错误标记，而不是渲染前台模板
            if (LocalUrl(form["failureUrl"].ToString()) is { } failureUrl)
            {
                var separator = failureUrl.Contains('?') ? '&' : '?';
                http.Response.Redirect($"{failureUrl}{separator}error=1&userName={Uri.EscapeDataString(userName)}{(returnUrl is null ? "" : "&returnUrl=" + Uri.EscapeDataString(returnUrl))}");
                return;
            }

            await renderer.RenderPageAsync(http, "account-login", Data("登录名或密码不对，或账户已锁定", returnUrl, userName), StatusCodes.Status200OK, cancellationToken);
            return;
        }

        await UserEndpoints.SignInAsync(http, user, persistent: form["remember"].Count > 0);
        http.Response.Redirect(returnUrl ?? "/");
    }

    private static async Task LogoutAsync(HttpContext http, IAntiforgery antiforgery, CancellationToken cancellationToken)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsync("表单已过期，请重试", cancellationToken);
            return;
        }

        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var form = http.Request.HasFormContentType ? await http.Request.ReadFormAsync(cancellationToken) : null;
        http.Response.Redirect(LocalUrl(form?["returnUrl"].ToString()) ?? "/");
    }

    private static Task DeniedAsync(HttpContext http, IPageRenderer renderer, CancellationToken cancellationToken) =>
        renderer.RenderPageAsync(http, "account-denied", new Dictionary<string, object?>(StringComparer.Ordinal) { ["return_url"] = LocalUrl(http.Request.Query["returnUrl"].ToString()) }, StatusCodes.Status403Forbidden, cancellationToken);

    private static Dictionary<string, object?> Data(string? error, string? returnUrl, string? userName) => new(StringComparer.Ordinal)
    {
        ["error"] = error,
        ["return_url"] = returnUrl,
        ["user_name"] = userName,
        ["action"] = "/account/login",
    };

    /// <summary>只接受站内路径（防开放跳转）。</summary>
    private static string? LocalUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal) && !value.StartsWith("/\\", StringComparison.Ordinal) ? value : null;
}
