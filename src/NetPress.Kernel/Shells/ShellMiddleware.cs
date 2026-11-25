using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace NetPress.Kernel.Shells;

/// <summary>
/// 宿主中间件：宿主自己的端点（健康检查、静态资源）照常走；其余请求取当前 Shell、请求计数 +1、
/// 从 Shell 容器创建请求作用域设为 <see cref="HttpContext.RequestServices"/>，交给该 Shell 的管线。
/// </summary>
public sealed class ShellMiddleware(RequestDelegate next, ShellHost shellHost)
{
    /// <summary>处理请求。</summary>
    /// <param name="context">请求上下文。</param>
    /// <returns>完成任务。</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.GetEndpoint() is not null)
        {
            await next(context);
            return;
        }

        ShellContext shell;
        try
        {
            shell = shellHost.Enter();
        }
        catch (ShellNotReadyException)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = "2";
            context.Response.ContentType = "text/plain; charset=utf-8";
            await context.Response.WriteAsync("NetPress 正在启动，请稍候。", context.RequestAborted);
            return;
        }

        try
        {
            NetPress.Caching.FastPageRenderSlot renderSlot = default;
            if (shell.FastPageCache is { } fastCache)
            {
                if (await fastCache.TryServeAsync(context, context.RequestAborted))
                {
                    return;
                }

                renderSlot = await fastCache.AcquireRenderSlotAsync(context, context.RequestAborted);
            }

            await using (renderSlot)
            {
                if (renderSlot.RetryServe && shell.FastPageCache is { } retryCache
                    && await retryCache.TryServeAsync(context, context.RequestAborted))
                {
                    return;
                }

                var original = context.RequestServices;
                await using var scope = shell.CreateScope();
                context.RequestServices = scope.ServiceProvider;
                try
                {
                    await shell.Pipeline(context);
                }
                finally
                {
                    context.RequestServices = original;
                }
            }
        }
        finally
        {
            shell.Exit();
        }
    }
}

/// <summary>把 Shell 中间件挂进宿主管线。</summary>
public static class ShellApplicationBuilderExtensions
{
    /// <summary>在宿主端点之后、兜底之前挂上 Shell 中间件：没有匹配到宿主端点的请求都交给当前 Shell。</summary>
    /// <param name="app">宿主管线。</param>
    /// <returns>同一个管线。</returns>
    public static IApplicationBuilder UseNetPressShell(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<ShellMiddleware>();
    }
}
