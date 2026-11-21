using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Kernel.Shells;

namespace NetPress.Admin;

/// <summary>
/// 站点还没安装（没有站点行）时的放行与跳转，挂在每个 Shell 的管线最前面（认证之后、端点之前；端点中间件会吃掉匹配到的请求，
/// 所以这一层必须排在它前面）。放行安装向导 <c>/setup</c>、Blazor 与静态资源（<c>/_…</c>、<c>/favicon.ico</c>）、以及 REST（<c>/api/…</c>，
/// 其中只有 <c>/api/v1/setup</c> 在未安装时有东西）；其余请求——前台 <c>/</c>、后台 <c>/admin/*</c> 与登录页——一律 302 到 <c>/setup</c>。
/// 装好之后这一层什么也不做。
/// </summary>
internal sealed class SetupGate : IShellPipelineContributor
{
    /// <inheritdoc />
    public int Order => -500;

    /// <inheritdoc />
    public void Configure(IApplicationBuilder app, ShellBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.Use(static async (http, next) =>
        {
            var site = http.RequestServices.GetService<SiteSnapshotProvider>();
            if (site is null || site.Current.IsInstalled || Allowed(http.Request.Path))
            {
                await next(http);
                return;
            }

            http.Response.Redirect(AdminPaths.Setup);
        });
    }

    /// <summary>未安装时也照常处理的路径。</summary>
    private static bool Allowed(PathString path) =>
        path.StartsWithSegments(AdminPaths.Setup, StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase)
        || path.Value is { Length: > 1 } value && value.StartsWith("/_", StringComparison.Ordinal);
}
