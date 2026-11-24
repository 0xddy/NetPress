using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;

namespace NetPress.Admin.Endpoints;

/// <summary>后台已验过登录、表单类型与防伪令牌的表单提交上下文。</summary>
internal readonly record struct AdminFormSubmission(IFormCollection Form, string ReturnUrl, bool Ajax);

/// <summary>后台动作端点的统一表单与防伪守卫。</summary>
internal static class AdminFormGuard
{
    /// <summary>
    /// 校验当前用户已登录、请求为表单提交，并验证防伪令牌；失败时按约定写回 401/400 或错误提示重定向。
    /// </summary>
    internal static async Task<AdminFormSubmission?> ReadFormAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        string defaultReturnUrl,
        CancellationToken cancellationToken,
        Func<AdminFormSubmission, Task>? onExpired = null,
        IStringLocalizer? translator = null,
        Func<IFormCollection, string>? resolveDefaultReturnUrl = null,
        bool authenticated = true)
    {
        if (!authenticated || http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return null;
        }

        if (!http.Request.HasFormContentType)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return null;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var ajax = form["ajax"].ToString() == "1";
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString())
            ?? resolveDefaultReturnUrl?.Invoke(form)
            ?? defaultReturnUrl;
        var submission = new AdminFormSubmission(form, returnUrl, ajax);
        try
        {
            await antiforgery.ValidateRequestAsync(http);
            return submission;
        }
        catch (AntiforgeryValidationException)
        {
            if (onExpired is not null)
            {
                await onExpired(submission);
            }
            else if (translator is not null)
            {
                AdminFlash.Error(http.Response, translator["AdminAction.TheFormHasExpiredPleaseTryAgain"].Value);
                http.Response.Redirect(returnUrl);
            }
            else
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
            }

            return null;
        }
    }

    /// <summary>验证非表单或自定义 JSON 端点的防伪令牌。</summary>
    internal static async Task<bool> ValidateAntiforgeryAsync(HttpContext http, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
    }
}
