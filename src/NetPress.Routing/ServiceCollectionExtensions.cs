using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Kernel.Shells;
using NetPress.Media;
using NetPress.Rendering;

namespace NetPress.Routing;

/// <summary>注册路由子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册固定链接路由器、请求上下文、前端控制器与草稿预览，并把前端控制器挂为每个 Shell 管线的兜底。</summary>
    /// <param name="services">服务集合。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressRouting(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(static (shell, _) =>
        {
            shell.AddSingleton<PermalinkRouter>();
            shell.AddSingleton<IPermalinkRouter>(static sp => sp.GetRequiredService<PermalinkRouter>());
            shell.AddScoped<RequestContext>();
            shell.AddScoped<IRequestContext>(static sp => sp.GetRequiredService<RequestContext>());
            shell.AddScoped<IContentImageRenderer, ContentImageRenderer>();
            shell.AddScoped<FrontController>();
            shell.AddScoped<IPublicRequestDispatcher>(static sp => sp.GetRequiredService<FrontController>());
            shell.AddScoped<IAttachmentPageAccess, AttachmentPageAccess>();
            shell.AddScoped<ContentPreviewHandler>();
            shell.AddScoped<IContentPasswordGate, ContentPasswordGate>();
            shell.AddScoped<Comments.ICommenterCookies, CommenterCookies>();
            shell.AddScoped<Comments.ICommentPendingAccess, CommentPendingAccess>();
        }));
        services.AddSingleton<IShellPipelineContributor, ContentPreviewPipeline>();
        services.AddSingleton<IShellPipelineContributor, FrontControllerPipeline>();
        return services;
    }

    /// <summary>草稿预览：排在前端控制器之前（认证之后），只接 <c>/_np/preview/{id}</c>，其余请求照旧往后走。</summary>
    private sealed class ContentPreviewPipeline : IShellPipelineContributor
    {
        public int Order => int.MaxValue - 1;

        public void Configure(IApplicationBuilder app, ShellBuildContext context)
        {
            ArgumentNullException.ThrowIfNull(app);
            app.Use(static async (http, next) =>
            {
                if (!ContentPreviewHandler.TryMatch(http.Request.Path, out var id))
                {
                    await next(http);
                    return;
                }

                await http.RequestServices.GetRequiredService<ContentPreviewHandler>().HandleAsync(http, id);
            });
        }
    }

    /// <summary>兜底：没被别的中间件处理的请求都交给前端控制器。</summary>
    private sealed class FrontControllerPipeline : IShellPipelineContributor
    {
        public int Order => int.MaxValue;

        public void Configure(IApplicationBuilder app, ShellBuildContext context) =>
            app.Run(static http => http.RequestServices.GetRequiredService<FrontController>().HandleAsync(http));
    }
}
