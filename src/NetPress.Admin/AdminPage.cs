using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using NetPress.Admin.Services;

namespace NetPress.Admin;

/// <summary>
/// 后台页面的基类：要求登录（<see cref="AuthorizeAttribute"/>，静态渲染下由授权中间件跳登录页），
/// 提供当前用户上下文与「要求能力」的写法：<c>if (!await RequireAsync(Capabilities.SiteSettings)) return;</c>，
/// 之后在标记里用 <c>@if (Forbidden) { &lt;ForbiddenPanel /&gt; }</c> 渲染没有权限的整页状态（响应码 403）。
/// 插件的 Razor 页面也可以继承它（NetPress.Sdk 之外的类型，只在后台程序集里有）。
/// </summary>
[Authorize]
public abstract class AdminPage : ComponentBase
{
    /// <summary>当前请求（静态渲染时有）。</summary>
    [CascadingParameter]
    public HttpContext? HttpContext { get; set; }

    /// <summary>当前用户上下文。</summary>
    [Inject]
    protected AdminContext Admin { get; set; } = null!;

    /// <summary>是否已判定为没有权限。</summary>
    protected bool Forbidden { get; private set; }

    /// <summary>判定缺的能力（给「没有权限」页显示）。</summary>
    protected IReadOnlyList<string> RequiredCapabilities { get; private set; } = [];

    /// <summary>要求拥有这些能力里的任一个；没有就标记 <see cref="Forbidden"/> 并把响应码设成 403。</summary>
    /// <param name="capabilities">能力名。</param>
    /// <returns>有则为 <see langword="true"/>。</returns>
    protected async ValueTask<bool> RequireAsync(params IReadOnlyList<string> capabilities)
    {
        if (await Admin.HasAnyAsync(capabilities, HttpContext?.RequestAborted ?? CancellationToken.None))
        {
            return true;
        }

        Forbid(capabilities);
        return false;
    }

    /// <summary>直接标记为没有权限（对象级判定失败时用）。</summary>
    /// <param name="capabilities">缺的能力。</param>
    protected void Forbid(IReadOnlyList<string> capabilities)
    {
        Forbidden = true;
        RequiredCapabilities = capabilities;
        SetStatus(StatusCodes.Status403Forbidden);
    }

    /// <summary>设响应码（静态渲染且响应还没开始时有效）。</summary>
    /// <param name="statusCode">状态码。</param>
    protected void SetStatus(int statusCode)
    {
        if (HttpContext is { Response.HasStarted: false } http)
        {
            http.Response.StatusCode = statusCode;
        }
    }

    /// <summary>当前 GET/HEAD 请求路径不是规范路径时保留查询串执行 302 跳转。</summary>
    /// <param name="navigation">导航管理器。</param>
    /// <param name="canonicalPath">规范路径。</param>
    /// <returns>已发起跳转为 <see langword="true"/>。</returns>
    internal bool RedirectToCanonical(NavigationManager navigation, string canonicalPath)
    {
        if (HttpContext is not { Request.Method: var method } || (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method)))
        {
            return false;
        }

        var uri = new Uri(navigation.Uri);
        var actualPath = uri.AbsolutePath.Length > 1 ? uri.AbsolutePath.TrimEnd('/') : uri.AbsolutePath;
        if (string.Equals(actualPath, canonicalPath, StringComparison.Ordinal))
        {
            return false;
        }

        navigation.NavigateTo(canonicalPath + uri.Query, replace: true);
        return true;
    }
}
